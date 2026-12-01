using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Shipments;

/// <summary>
/// FI-D58 send back on the van: after a posted receipt, the destination earmarks open damaged / rejected quantity onto the van's return leg (opened on its
/// Receive fit if needed). Nothing moves until the warehouse counts it: the counted quantity is booked Transit → source as a Return-to-source disposition,
/// a shortfall stays open for Resolve. 5 Box (50 pc) Main store -> BLR store; BLR accepts 3, damaged 1, rejected 1 (all posted).
/// </summary>
public class SendBackTests
{
    private static Task<string?> Field(Func<Task> act) => ShipmentWorld.FieldAsync(act);

    private sealed record Delivered(ShipmentWorld W, Shipment Outbound, Guid ConsignmentId, Guid LineId);

    private static async Task<Delivered> DeliveredAsync(bool post = true)
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var (ready, _) = await w.ReadyAsync(boxes: 5m);
        var c = ready.Consignments.Single();
        await w.DispatchAsync(ready.Id);
        var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 3m, damaged: 1m, rejected: 1m);
        if (post) await w.PostAsync(c.Id, receipt!.Id);
        return new Delivered(w, ready, c.Id, c.Lines.Single().Id);
    }

    private static async Task<ConsignmentSendBack?> SendBackAsync(Delivered d, decimal damaged, decimal rejected = 0m, Guid? branch = null, IEffectivePermissionService? permissions = null, string? key = null)
    {
        var lines = new List<SendBackLineInput>();
        if (damaged > 0) lines.Add(new SendBackLineInput(d.LineId, DispositionBucket.Damaged, damaged));
        if (rejected > 0) lines.Add(new SendBackLineInput(d.LineId, DispositionBucket.Rejected, rejected));
        await using var db = d.W.T.Db(branch ?? d.W.Blr);
        return await new ConsignmentReceivingService(db, permissions ?? ShipmentWorld.Everything()).CreateSendBackAsync(d.ConsignmentId, new CreateSendBackInput(lines, "broken seal", key), d.W.UserId);
    }

    private static async Task<ConsignmentSendBack?> ReceiveAsync(Delivered d, ConsignmentSendBack sb, Func<ConsignmentSendBackLine, decimal> counted, Guid? branch = null, IEffectivePermissionService? permissions = null)
    {
        await using var db = d.W.T.Db(branch ?? d.W.Main);
        return await new ConsignmentReceivingService(db, permissions ?? ShipmentWorld.Everything())
            .ReceiveSendBackAsync(sb.Id, new ReceiveSendBackInput(sb.Lines.Select(l => new ReceiveSendBackLineInput(l.Id, counted(l))).ToList()), d.W.UserId);
    }

    private static async Task<Shipment?> DispatchReturnAsync(Delivered d, Guid returnId)
    {
        await using var db = d.W.T.Db(d.W.Blr);
        return await new ShipmentService(db, ShipmentWorld.Everything()).DispatchAsync(returnId, new DispatchShipmentInput(null), d.W.UserId);
    }

    private static async Task<ConsignmentLine> LineAsync(Delivered d) => await d.W.LineAsync(d.LineId);

    [Fact]
    public async Task RoundTrip_EarmarkThenVanThenWarehouseCount_BooksOnlyWhatArrived_AndLeavesTheShortfallOpen()
    {
        var d = await DeliveredAsync();
        var w = d.W;
        Assert.Equal((30m, 20m), (await w.T.QohAsync(w.L.BlrStore), await w.T.QohAsync(w.L.Transit)));

        var sb = (await SendBackAsync(d, damaged: 1m, rejected: 1m))!;
        Assert.Equal(SendBackStatus.Planned, sb.Status);
        var line = await LineAsync(d);
        Assert.Equal((10m, 10m), (line.SendBackPendingDamagedBaseQty, line.SendBackPendingRejectedBaseQty));
        var back = await w.ReloadAsync(sb.ReturnShipmentId);                         // the van's return leg was opened for it
        Assert.Equal((d.Outbound.Vehicles.Single().Id, ShipmentStatus.ReadyToDispatch), (back.ReturnOfShipmentVehicleId!.Value, back.Status));
        Assert.Equal(20m, await w.T.QohAsync(w.L.Transit));                            // nothing moved

        await DispatchReturnAsync(d, back.Id);
        Assert.Equal(20m, await w.T.QohAsync(w.L.Transit));                            // still nothing moved: the goods were already in Transit
        await using (var db = w.T.Db()) Assert.Equal(SendBackStatus.InTransit, (await db.ConsignmentSendBacks.SingleAsync()).Status);

        // The warehouse finds the damaged box but not the rejected one.
        var counted = (await ReceiveAsync(d, sb, l => l.Bucket == DispositionBucket.Damaged ? 1m : 0m))!;
        Assert.Equal(SendBackStatus.Received, counted.Status);
        Assert.NotNull(counted.DispositionId);
        Assert.Equal((60m, 10m), (await w.T.QohAsync(w.L.MainStore), await w.T.QohAsync(w.L.Transit))); // 50 left + 10 back; 10 rejected still in Transit

        line = await LineAsync(d);
        Assert.Equal((0m, 0m, 10m, 0m), (line.SendBackPendingDamagedBaseQty, line.SendBackPendingRejectedBaseQty, line.DispositionedDamagedBaseQty, line.DispositionedRejectedBaseQty));
        Assert.Equal(10m, (await w.T.ReloadAsync(line.StockTransferId)).Lines.Single().ReturnedBaseQty);
        Assert.Equal(ShipmentStatus.Completed, (await w.ReloadAsync(back.Id)).Status);           // a send-back-only trip is done once counted

        // The shortfall is an ordinary open discrepancy for Resolve.
        await w.DispositionAsync(d.ConsignmentId, d.LineId, DispositionBucket.Rejected, DispositionAction.WriteOff, 1m);
        Assert.Equal(0m, await w.T.QohAsync(w.L.Transit));
        Assert.Equal(ConsignmentStatus.Reconciled, (await w.ReloadAsync(d.Outbound.Id)).Consignments.Single().Status);
        await w.AssertReconciledAsync("send-back");
        await w.T.AssertInvariantsAsync("send-back");
    }

    [Fact]
    public async Task Earmark_BlocksResolveOnTheSameQuantity_AndCancelGivesItBack()
    {
        var d = await DeliveredAsync();
        var sb = (await SendBackAsync(d, damaged: 1m))!;

        Assert.Equal("lines[0].quantity", await Field(() => d.W.DispositionAsync(d.ConsignmentId, d.LineId, DispositionBucket.Damaged, DispositionAction.WriteOff, 1m)));
        Assert.Equal("lines[0].quantity", await Field(() => SendBackAsync(d, damaged: 1m)));    // nothing damaged left open

        await using (var db = d.W.T.Db(d.W.Blr))
        {
            var cancelled = await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).CancelSendBackAsync(sb.Id, d.W.UserId);
            Assert.Equal(SendBackStatus.Cancelled, cancelled!.Status);
        }
        Assert.Equal(0m, (await LineAsync(d)).SendBackPendingDamagedBaseQty);
        Assert.Equal(ShipmentStatus.Draft, (await d.W.ReloadAsync(sb.ReturnShipmentId)).Status);  // nothing left to carry
        Assert.NotNull(await d.W.DispositionAsync(d.ConsignmentId, d.LineId, DispositionBucket.Damaged, DispositionAction.WriteOff, 1m));
    }

    [Fact]
    public async Task SendBack_NeedsAPostedReceipt_TheDestination_AndAVanThatHasNotLeft()
    {
        var unposted = await DeliveredAsync(post: false);
        Assert.Equal("lines[0].quantity", await Field(() => SendBackAsync(unposted, damaged: 1m)));

        var d = await DeliveredAsync();
        Assert.Null(await SendBackAsync(d, 1m, branch: d.W.Main, permissions: FakeScopedPermissions.AtBranch(d.W.Main, "StockTransfers.Receive")));
        await using (var db = d.W.T.Db(d.W.Blr))
        {
            var missing = new CreateSendBackInput([new SendBackLineInput(d.LineId, DispositionBucket.Missing, 1m)], null);
            Assert.Equal("lines[0].bucket", await Field(() => new ConsignmentReceivingService(db, ShipmentWorld.Everything()).CreateSendBackAsync(d.ConsignmentId, missing, d.W.UserId)));
        }

        var sb = (await SendBackAsync(d, damaged: 1m))!;
        await DispatchReturnAsync(d, sb.ReturnShipmentId);
        Assert.Equal("consignmentId", await Field(() => SendBackAsync(d, 0m, rejected: 1m)));      // the van's return trip has left
    }

    [Fact]
    public async Task Receive_OnlyAtTheWarehouse_OnlyOnceItLeft_EveryLineCounted_NeverMoreThanSent()
    {
        var d = await DeliveredAsync();
        var sb = (await SendBackAsync(d, damaged: 1m, rejected: 1m))!;

        Assert.Equal("status", await Field(() => ReceiveAsync(d, sb, _ => 1m)));                  // not left yet
        await DispatchReturnAsync(d, sb.ReturnShipmentId);

        Assert.Null(await ReceiveAsync(d, sb, _ => 1m, d.W.Blr, FakeScopedPermissions.AtBranch(d.W.Blr, "StockTransfers.Receive"))); // the branch cannot count it
        Assert.Equal("lines[0].receivedQuantity", await Field(() => ReceiveAsync(d, sb, _ => 2m)));
        await using (var db = d.W.T.Db(d.W.Main))
        {
            var partial = new ReceiveSendBackInput([new ReceiveSendBackLineInput(sb.Lines[0].Id, 1m)]);
            Assert.Equal("lines", await Field(() => new ConsignmentReceivingService(db, ShipmentWorld.Everything()).ReceiveSendBackAsync(sb.Id, partial, d.W.UserId)));
        }

        Assert.NotNull(await ReceiveAsync(d, sb, _ => 1m, d.W.Main, FakeScopedPermissions.AtBranch(d.W.Main, "StockTransfers.Receive")));
        Assert.Equal((70m, 0m), (await d.W.T.QohAsync(d.W.L.MainStore), await d.W.T.QohAsync(d.W.L.Transit)));
        Assert.Equal(ConsignmentStatus.Reconciled, (await d.W.ReloadAsync(d.Outbound.Id)).Consignments.Single().Status);
        await d.W.T.AssertInvariantsAsync("received all");
    }

    [Fact]
    public async Task MixedReturnLeg_ReturnRequestPlusSendBack_DispatchesTogether_AndTheSendBackStaysReceivable()
    {
        var d = await DeliveredAsync();
        var w = d.W;
        var sb = (await SendBackAsync(d, damaged: 1m))!;                               // opens the return leg
        var request = await w.ApprovedPenAsync(1m, source: w.L.BlrStore, destination: w.L.MainStore);
        var legId = (await w.ReloadAsync(sb.ReturnShipmentId)).Vehicles.Single().Id;
        await using (var db = w.T.Db(w.Blr))
        {
            var svc = new ShipmentService(db, ShipmentWorld.Everything());
            var planned = await svc.AllocateAsync(sb.ReturnShipmentId, new AllocateShipmentInput(request.Lines.Single().Id, w.T.Box, 1m, null, legId), w.UserId);
            Assert.Equal(ShipmentStatus.Draft, planned!.Status);                       // a consignment still to load holds the leg back
        }
        Consignment c;
        await using (var db = w.T.Db(w.Blr))
        {
            var svc = new ShipmentService(db, ShipmentWorld.Everything());
            c = (await w.ReloadAsync(sb.ReturnShipmentId)).Consignments.Single();
            var loaded = await svc.LoadAsync(sb.ReturnShipmentId, c.Id, new LoadConsignmentInput([new LoadConsignmentLineInput(c.Lines.Single().Id, 1m)]), w.UserId);
            Assert.Equal(ShipmentStatus.ReadyToDispatch, loaded!.Status);
        }
        await DispatchReturnAsync(d, sb.ReturnShipmentId);
        await using (var db = w.T.Db()) Assert.Equal(SendBackStatus.InTransit, (await db.ConsignmentSendBacks.SingleAsync()).Status);

        // The return request is received first; the leg's status follows its consignments, the send-back stays on board and receivable.
        var r = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 1m, branch: w.Main);
        await w.PostAsync(c.Id, r!.Id, branch: w.Main);
        Assert.NotNull(await ReceiveAsync(d, sb, _ => 1m));
        Assert.Equal((70m, 10m), (await w.T.QohAsync(w.L.MainStore), await w.T.QohAsync(w.L.Transit))); // 50 + 10 return + 10 damaged back; 10 rejected open
        await w.AssertReconciledAsync("mixed");
        await w.T.AssertInvariantsAsync("mixed");
    }
}

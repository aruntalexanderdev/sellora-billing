using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;
using static Sellora.Tests.Ai.AiAssistedSavePathTests;

namespace Sellora.Tests.Ai;

/// <summary>D7 audit marker on the stock-transfer (create, update draft, receive), shipment (create, update) and consignment (receipt, send-back) paths: notes only.</summary>
public class AiAssistedTransferShipmentTests
{
    private const string Text = "Cartons were wet on arrival, driver Suresh signed";

    private static async Task<SavePath> BuildAsync(string name)
    {
        switch (name)
        {
            case "StockTransferCreate":
            {
                var t = await TransferWorld.CreateAsync();
                return new(AuditTargets.StockTransfer, "notes", "reason", true, async (m, text, key) =>
                {
                    await using var db = t.Db(t.Main);
                    return (await new StockTransferService(db, TransferWorld.Everything()).CreateAsync(
                        new CreateStockTransferInput(t.L.MainStore, t.L.BlrStore, text, false, [t.Pen(t.Box, 2m)], key) { AiAssistedFields = m }, t.W.UserId)).Id;
                }, async () => { await using var db = t.Db(); return (await db.StockTransfers.CountAsync()).ToString(); }, t.Db());
            }
            case "StockTransferUpdateDraft":
            {
                var t = await TransferWorld.CreateAsync();
                var draft = await t.CreateTransferAsync(t.L.MainStore, t.L.BlrStore, [t.Pen(t.Box, 2m)]);
                return new(AuditTargets.StockTransfer, "notes", "reason", false, async (m, text, _) =>
                {
                    await using var db = t.Db(t.Main);
                    await new StockTransferService(db, TransferWorld.Everything()).UpdateDraftAsync(draft.Id,
                        new UpdateStockTransferInput(t.L.MainStore, t.L.BlrStore, text, [t.Pen(t.Box, 3m)]) { AiAssistedFields = m }, t.W.UserId);
                    return draft.Id;
                }, async () => { await using var db = t.Db(); return (await db.StockTransfers.AsNoTracking().SingleAsync()).Notes ?? ""; }, t.Db());
            }
            case "StockTransferReceive":
            {
                var t = await TransferWorld.CreateAsync();
                await t.StockPenAsync(t.L.MainStore, 100m);
                var approved = await t.ApprovedAsync(t.L.MainStore, t.L.BlrStore, t.Pen(t.Box, 5m));
                await t.DispatchAsRequestedAsync(approved.Id);
                var line = (await t.ReloadAsync(approved.Id)).Lines.Single();
                return new(AuditTargets.StockTransferReceipt, "notes", "reason", true, async (m, text, key) =>
                {
                    await t.ReceiveAsync(approved.Id, new ReceiveStockTransferInput(text, [new ReceiveStockTransferLineInput(line.Id, t.Box, 5m, 0m)], key) { AiAssistedFields = m });
                    await using var db = t.Db();
                    return (await db.StockTransferReceipts.AsNoTracking().SingleAsync()).Id;
                }, async () => { await using var db = t.Db(); return (await db.StockTransferReceipts.CountAsync()).ToString(); }, t.Db());
            }
            case "ShipmentCreate":
            {
                var w = await ShipmentWorld.CreateAsync(0m);
                return new(AuditTargets.Shipment, "notes", "reason", true, async (m, text, key) =>
                {
                    await using var db = w.T.Db(w.Main);
                    return (await new ShipmentService(db, ShipmentWorld.Everything()).CreateAsync(
                        new CreateShipmentInput(w.L.MainStore, TransportMode.Road, TransportVia.OwnFleet, null, null, null, null, text, key) { AiAssistedFields = m }, w.UserId)).Id;
                }, async () => { await using var db = w.T.Db(); return (await db.Shipments.CountAsync()).ToString(); }, w.T.Db());
            }
            case "ShipmentUpdate":
            {
                var w = await ShipmentWorld.CreateAsync(0m);
                var s = await w.CreateShipmentAsync();
                return new(AuditTargets.Shipment, "notes", "reason", false, async (m, text, _) =>
                {
                    await using var db = w.T.Db(w.Main);
                    await new ShipmentService(db, ShipmentWorld.Everything()).UpdateAsync(s.Id,
                        new UpdateShipmentInput(TransportMode.Road, TransportVia.OwnFleet, null, null, null, null, text) { AiAssistedFields = m }, w.UserId);
                    return s.Id;
                }, async () => { await using var db = w.T.Db(); return (await db.Shipments.AsNoTracking().SingleAsync()).Notes ?? ""; }, w.T.Db());
            }
            case "ConsignmentReceipt":
            {
                var w = await ShipmentWorld.CreateAsync(100m);
                var (ready, _) = await w.ReadyAsync(boxes: 5m);
                var c = ready.Consignments.Single();
                await w.DispatchAsync(ready.Id);
                return new(AuditTargets.ConsignmentReceipt, "notes", "reason", true, async (m, text, key) =>
                {
                    await using var db = w.T.Db(w.Blr);
                    await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).RecordAsync(c.Id,
                        new RecordReceiptInput([new ReceiptLineInput(c.Lines.Single().Id, 3m, 0m, 0m, 0m)], text, key) { AiAssistedFields = m }, w.UserId);
                    await using var q = w.T.Db();
                    return (await q.ConsignmentReceipts.AsNoTracking().SingleAsync()).Id;
                }, async () => { await using var db = w.T.Db(); return (await db.ConsignmentReceipts.CountAsync()).ToString(); }, w.T.Db());
            }
            case "ConsignmentSendBack":
            {
                var w = await ShipmentWorld.CreateAsync(100m);
                var (ready, _) = await w.ReadyAsync(boxes: 5m);
                var c = ready.Consignments.Single();
                await w.DispatchAsync(ready.Id);
                var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 3m, damaged: 1m, rejected: 1m);
                await w.PostAsync(c.Id, receipt!.Id);
                return new(AuditTargets.ConsignmentSendBack, "notes", "reason", true, async (m, text, key) =>
                {
                    await using var db = w.T.Db(w.Blr);
                    await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).CreateSendBackAsync(c.Id,
                        new CreateSendBackInput([new SendBackLineInput(c.Lines.Single().Id, DispositionBucket.Damaged, 1m)], text, key) { AiAssistedFields = m }, w.UserId);
                    await using var q = w.T.Db();
                    return (await q.ConsignmentSendBacks.AsNoTracking().SingleAsync()).Id;
                }, async () => { await using var db = w.T.Db(); return (await db.ConsignmentSendBacks.CountAsync()).ToString(); }, w.T.Db());
            }
            default: throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    public static TheoryData<string> AllPaths() => new()
    {
        "StockTransferCreate", "StockTransferUpdateDraft", "StockTransferReceive", "ShipmentCreate", "ShipmentUpdate", "ConsignmentReceipt", "ConsignmentSendBack",
    };

    public static TheoryData<string> ReplayPaths() => new() { "StockTransferCreate", "StockTransferReceive", "ShipmentCreate", "ConsignmentReceipt", "ConsignmentSendBack" };

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithTheMarker_WritesExactlyOneEvent_OnTheRightTarget_WithNoFreeText(string path)
    {
        var p = await BuildAsync(path);

        var target = await p.Save([AiAudit.F("notes", AiAssistMode.Shorter, "ml")], Text, null);

        var e = Assert.Single(await AiAudit.EventsAsync(p.Db));
        AiAudit.AssertMarker(e, p.TargetType, target, "notes", AiAssistMode.Shorter, "ml", Text);
    }

    [Theory]
    [MemberData(nameof(ReplayPaths))]
    public async Task Save_ReplayedWithTheSameIdempotencyKey_WritesTheMarkerOnce(string path)
    {
        var p = await BuildAsync(path);
        var marks = new[] { AiAudit.F("notes") };

        var first = await p.Save(marks, Text, "key-1");
        var before = await p.Snapshot();
        try { await p.Save(marks, Text, "key-1"); } catch (DomainValidationException) { /* a replay may also be refused outright; either way nothing is written */ }

        Assert.Equal(before, await p.Snapshot());
        var e = Assert.Single(await AiAudit.EventsAsync(p.Db));
        Assert.Equal(first, e.TargetId);
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithABlankNote_WritesNoEvent_AndTheDocumentIsStillSaved(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        await p.Save([AiAudit.F("notes")], "   ", null);

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
        Assert.NotEqual(before, await p.Snapshot());
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithoutTheMarker_WritesNoEvent_AndBehavesAsBefore(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        await p.Save(null, Text, null);

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
        Assert.NotEqual(before, await p.Snapshot());
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithReason_NotAllowedForNotesOnlyMethods_Is400OnAiAssistedFields_AndSavesNothing(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => p.Save([AiAudit.F("reason")], Text, null));

        Assert.Equal("aiAssistedFields", ex.Field);
        Assert.Equal(before, await p.Snapshot());
        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithDuplicateOrTooManyOrBadLanguageMarkers_Is400_AndSavesNothing(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        foreach (var bad in new IReadOnlyList<AiAssistedField>[] { [AiAudit.F("notes"), AiAudit.F("notes")], [AiAudit.F("notes"), AiAudit.F("reason"), AiAudit.F("x")], [AiAudit.F("notes", language: "xx")] })
        {
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => p.Save(bad, Text, null));
            Assert.Equal("aiAssistedFields", ex.Field);
        }

        Assert.Equal(before, await p.Snapshot());
        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }
}

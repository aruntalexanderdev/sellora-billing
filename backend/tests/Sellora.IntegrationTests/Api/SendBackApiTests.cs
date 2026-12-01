using System.Net;
using System.Text.Json;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;
using static Sellora.IntegrationTests.TestData.ShipmentHttp;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// FI-D58 over HTTP on PostgreSQL: the destination sends posted damaged goods back on the van (the return leg is opened inside the same transaction), the return
/// trip leaves with no stock movement, the warehouse counts it (Transit → source, once, idempotent), the shortfall stays open, and the transit reconciliation
/// script stays clean.
/// </summary>
[Collection(PostgresCollection.Name)]
public class SendBackApiTests(PostgresFixture postgres)
{
    [Fact]
    public async Task SendBack_OpensTheReturnLeg_LeavesWithoutStock_AndTheWarehouseCountBooksOnlyWhatArrived()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var request = await RequestAsync(s, s.AStore, 30m);
        var shipment = await NewShipmentAsync(s, TransportMode.Courier, TransportVia.ExternalProvider, "DHL", "AWB-" + Guid.NewGuid().ToString("N")[..8]);
        var sid = IdOf(shipment);
        var withVan = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/shipments/{sid}/vehicles",
            new AddShipmentVehicleRequest(null, "KA-" + Guid.NewGuid().ToString("N")[..6], "Truck", "Ravi", null), s.Src));
        var leg = withVan.GetProperty("vehicles")[0].GetProperty("id").GetGuid();
        var planned = await OkAsync(await AllocateAsync(s, sid, LineOf(request), 30m));
        var cons = ConsignmentTo(planned, s.AStore);
        var cid = IdOf(cons);
        var lid = LineOfConsignment(cons).GetProperty("id").GetGuid();
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Put, $"/api/v1/shipments/{sid}/consignments/{cid}/vehicle", new AssignConsignmentVehicleRequest(leg), s.Src));
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/shipments/{sid}/consignments/{cid}/load", new LoadConsignmentRequest([new LoadConsignmentLineRequest(lid, 30m)]), s.Src));
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/shipments/{sid}/dispatch", null, s.Src));

        // A receives 20, damaged 6, rejected 4, and posts.
        var recorded = await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/receipts",
            new RecordReceiptRequest([new ReceiptLineRequest(lid, 20m, 6m, 4m, 0m)], "api"), s.A);
        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/receipts/{IdOf(await JsonAsync(recorded))}/post", null, s.A));
        var srcBefore = await QohAsync(s, s.SrcStore);
        var transit0 = await TransitQohAsync(s);                                       // the 10 damaged / rejected are still in Transit

        // Send 6 damaged + 4 rejected back: the van's return leg is opened in the same transaction.
        var key = "sb-" + Guid.NewGuid().ToString("N");
        var sent = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/send-backs",
            new CreateSendBackRequest([new SendBackLineRequest(lid, DispositionBucket.Damaged, 6m), new SendBackLineRequest(lid, DispositionBucket.Rejected, 4m)], "torn cartons"), s.A, key));
        Assert.Equal("Planned", sent.GetProperty("status").GetString());
        var replay = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/send-backs",
            new CreateSendBackRequest([new SendBackLineRequest(lid, DispositionBucket.Damaged, 6m)], null), s.A, key));
        Assert.Equal(IdOf(sent), IdOf(replay));
        var returnId = sent.GetProperty("returnShipmentId").GetGuid();
        Assert.Equal(leg, await ScalarAsync(s, $"""SELECT "ReturnOfShipmentVehicleId" FROM "Shipments" WHERE "Id" = '{returnId}'"""));
        Assert.Equal("ReadyToDispatch", await ScalarAsync<string>(s, $"""SELECT "Status" FROM "Shipments" WHERE "Id" = '{returnId}'"""));

        // The return trip leaves: nothing moves.
        var gone = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/shipments/{returnId}/dispatch", null, s.A));
        Assert.Equal("Dispatched", gone.GetProperty("status").GetString());
        Assert.Equal(transit0, await TransitQohAsync(s));

        // The warehouse counts 6 damaged, 3 rejected (one rejected never arrived).
        var lines = sent.GetProperty("lines").EnumerateArray().ToList();
        var count = new ReceiveSendBackRequest(lines.Select(l => new ReceiveSendBackLineRequest(IdOf(l),
            l.GetProperty("bucket").GetString() == "Damaged" ? 6m : 3m)).ToList());
        var rkey = "sbr-" + Guid.NewGuid().ToString("N");
        var counted = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/send-backs/{IdOf(sent)}/receive", count, s.Src, rkey));
        Assert.Equal("Received", counted.GetProperty("status").GetString());
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/send-backs/{IdOf(sent)}/receive", count, s.Src, rkey)); // replay
        Assert.Equal((srcBefore + 9m, transit0 - 9m), (await QohAsync(s, s.SrcStore), await TransitQohAsync(s)));
        Assert.Equal("Completed", await ScalarAsync<string>(s, $"""SELECT "Status" FROM "Shipments" WHERE "Id" = '{returnId}'"""));
        Assert.Equal(1m, await ScalarAsync<decimal>(s, $"""SELECT "RejectedBaseQty" - "DispositionedRejectedBaseQty" FROM "ConsignmentLines" WHERE "Id" = '{lid}'"""));
        await AssertTransitReconciliationCleanAsync(s.W.Host.Database, "send-back");

        var listed = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Get, "/api/v1/send-backs?view=returning&scope=company", null, s.Src));
        Assert.Contains(IdOf(sent), listed.EnumerateArray().Select(IdOf));
    }

    private static Task<T> ScalarAsync<T>(ShipScene s, string sql) => CompanyMigrations.ScalarAsync<T>(s.W.Host.Database, sql);
    private static Task<Guid> ScalarAsync(ShipScene s, string sql) => CompanyMigrations.ScalarAsync<Guid>(s.W.Host.Database, sql);
}

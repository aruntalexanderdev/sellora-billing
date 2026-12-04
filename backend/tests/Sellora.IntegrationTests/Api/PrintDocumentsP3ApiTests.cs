using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Domain.Stock;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;
using static Sellora.IntegrationTests.TestData.ShipmentHttp;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// print-documents P3 on real PostgreSQL (docs/features/print-documents.md "P3 design", AC35-AC40, PD-D42..PD-D47): the <c>AddPrintSnapshotsP3</c> migration and its validation SQL, the post-deploy backfill
/// <c>2026.12.04.005</c> (fills, idempotent, no-op when the columns are absent) with <c>V__print-documents-p3-snapshot.sql</c>, and the six P3 print endpoints over HTTP (the new LINQ uses
/// IgnoreQueryFilters joins and string concatenation that EF InMemory does not exercise). Mirrors <see cref="PrintDocumentsP2ApiTests"/>.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PrintDocumentsP3ApiTests(PostgresFixture postgres)
{
    private const string MigrationId = "20261204050610_AddPrintSnapshotsP3";
    private const string BackfillFile = "2026.12.04.005__print-documents-p3-snapshot-backfill.sql";
    private const string ValidationFile = "V__print-documents-p3-snapshot.sql";

    private static readonly string[] Slugs = ["stock-transfer", "shipment", "consignment", "send-back", "stock-adjustment", "expense"];
    private static readonly SemaphoreSlim RoleGate = new(1, 1);
    private static readonly Dictionary<string, Guid> RoleByName = [];

    private static string MigrationValidationSql() =>
        File.ReadAllText(BackfillScript.RepoPath("backend", "src", "Sellora.Infrastructure", "Data", "Migrations", "Sql", MigrationId + ".validation.sql"));

    private static string BackfillSql() => File.ReadAllText(BackfillScript.RepoPath("backend", "db", "scripts", BackfillFile));

    private static string SnapshotValidationSql() => File.ReadAllText(BackfillScript.RepoPath("backend", "db", "validation", ValidationFile));

    /// <summary>Runs every statement of a validation file (comment lines dropped, one statement per terminated block) and returns the row counts.</summary>
    private static async Task<List<(string Sql, int Rows)>> RunValidationAsync(NpgsqlConnection connection, string text)
    {
        var statements = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("--")))
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var results = new List<(string, int)>();
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = 0;
            while (await reader.ReadAsync()) rows++;
            results.Add((sql, rows));
        }
        return results;
    }

    private static async Task<long> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<NpgsqlConnection> OpenAsync(BranchApiWorld w)
    {
        var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    // ---- fixtures ----------------------------------------------------------------------------------------------------------------------

    /// <summary>An approved transfer request of <paramref name="pieces"/> from the scene's source to branch A (written by the new code, so it carries its snapshot); returns the transfer id and its line id.</summary>
    private static async Task<(Guid Id, Guid LineId)> NewTransferAsync(ShipScene s, decimal pieces = 10m)
    {
        var request = await RequestAsync(s, s.AStore, pieces);
        return (IdOf(request), LineOf(request));
    }

    private static async Task<Guid> NewAdjustmentAsync(BranchApiWorld w, Guid? branch = null) =>
        IdOf(await JsonAsync(await w.AdjustmentAsync(branch)));

    /// <summary>A decrease that draws on the scene source's batches (value = sum of batch cost).</summary>
    private static async Task<Guid> NewDecreaseAsync(ShipScene s)
    {
        var response = await AdjustDownAsync(s, 2m);
        Check(response, "decrease adjustment");
        return IdOf(await JsonAsync(response));
    }

    private static async Task<Guid> NewExpenseAsync(BranchApiWorld w)
    {
        var response = await w.ExpenseAsync();
        Check(response, "expense");
        return IdOf(await JsonAsync(response));
    }

    /// <summary>A dispatched shipment of <paramref name="pieces"/> to branch A: (shipment id, consignment id, consignment line id).</summary>
    private static async Task<(Guid Shipment, Guid Consignment, Guid Line)> DispatchedAsync(ShipScene s, decimal pieces = 10m)
    {
        var request = await RequestAsync(s, s.AStore, pieces);
        var ready = await ReadyShipmentAsync(s, (request, pieces));
        var sid = IdOf(ready);
        await OkAsync(await DispatchShipmentAsync(s, sid));
        var consignment = ConsignmentTo(ready, s.AStore);
        return (sid, IdOf(consignment), LineOfConsignment(consignment).GetProperty("id").GetGuid());
    }

    /// <summary>A consignment of <paramref name="pieces"/> that left on an own vehicle, was counted at A with half damaged, and had the damaged half sent back; returns (shipment, consignment, send-back) ids.</summary>
    private static async Task<(Guid Shipment, Guid Consignment, Guid SendBack)> SentBackAsync(ShipScene s, decimal pieces = 10m)
    {
        var request = await RequestAsync(s, s.AStore, pieces);
        var shipment = await NewShipmentAsync(s, TransportMode.Courier, TransportVia.ExternalProvider, "DHL", "AWB-" + Guid.NewGuid().ToString("N")[..8]);
        var sid = IdOf(shipment);
        var withVan = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/shipments/{sid}/vehicles",
            new AddShipmentVehicleRequest(null, "KA-" + Guid.NewGuid().ToString("N")[..6], "Truck", "Ravi", null), s.Src));
        var leg = withVan.GetProperty("vehicles")[0].GetProperty("id").GetGuid();
        var planned = await OkAsync(await AllocateAsync(s, sid, LineOf(request), pieces));
        var consignment = ConsignmentTo(planned, s.AStore);
        var cid = IdOf(consignment);
        var lid = LineOfConsignment(consignment).GetProperty("id").GetGuid();
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Put, $"/api/v1/shipments/{sid}/consignments/{cid}/vehicle", new AssignConsignmentVehicleRequest(leg), s.Src));
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/shipments/{sid}/consignments/{cid}/load", new LoadConsignmentRequest([new LoadConsignmentLineRequest(lid, pieces)]), s.Src));
        await OkAsync(await DispatchShipmentAsync(s, sid));

        var half = pieces / 2m;
        var recorded = await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/receipts", new RecordReceiptRequest([new ReceiptLineRequest(lid, half, half, 0m, 0m)], "api"), s.A);
        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);
        await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/receipts/{IdOf(await JsonAsync(recorded))}/post", null, s.A));
        var sent = await OkAsync(await SendAsync(s.W.Admin, HttpMethod.Post, $"/api/v1/consignments/{cid}/send-backs",
            new CreateSendBackRequest([new SendBackLineRequest(lid, DispositionBucket.Damaged, half)], "torn cartons"), s.A, "sb-" + Guid.NewGuid().ToString("N")));
        return (sid, cid, IdOf(sent));
    }

    private static async Task<Guid> RoleAsync(BranchApiWorld w, string name, string[] codes, RoleScope? scope = null, Guid? branch = null)
    {
        await RoleGate.WaitAsync();
        try
        {
            var key = name + ":" + branch;
            if (RoleByName.TryGetValue(key, out var id)) return id;
            var response = await w.SendAsync(HttpMethod.Post, "/api/v1/roles", new CreateRoleRequest("PP3 " + name + Guid.NewGuid().ToString("N")[..6], null, codes, scope, branch));
            Check(response, "create role " + name);
            return RoleByName[key] = IdOf(await JsonAsync(response));
        }
        finally { RoleGate.Release(); }
    }

    /// <summary>A user confined to <paramref name="branch"/> who holds <paramref name="codes"/> there (the pattern of ShipmentDispatchApiTests).</summary>
    private static async Task<RestrictedUser> BranchUserAsync(RestrictedUserWorld r, Guid branch, params string[] codes)
    {
        var user = await r.CreateAsync("pp3", await RoleAsync(r.World, "harmless", ["Sales.View"]), CompanyAccessScope.AssignedBranches, [branch], branch);
        var assigned = await r.World.SendAsync(HttpMethod.Post, $"/api/v1/users/{user.Id}/roles",
            new AssignRoleRequest(await RoleAsync(r.World, "br" + string.Join("", codes.Select(c => c.Replace(".", ""))), codes, RoleScope.Branch, branch), null));
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);
        return user;
    }

    private static Task<HttpResponseMessage> PrintAsync(BranchApiWorld w, string slug, Guid id, PrintFormat format = PrintFormat.A4, HttpClient? client = null, Guid? branch = null, bool preview = false, bool pdf = false) =>
        w.SendAsync(HttpMethod.Post, $"/api/v1/print/{slug}/{id}" + (pdf ? "/pdf" : ""), new PrintRequest(format, null, preview), branch, client);

    private static async Task<int> LogRowsAsync(BranchApiWorld w, Guid id)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.PrintLogs.CountAsync(l => l.DocumentId == id);
    }

    private static bool Visible(JsonElement doc) => doc.GetProperty("columns").GetProperty("value").GetBoolean();

    // ---- migration + validation SQL ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AddPrintSnapshotsP3_IsApplied_AndItsValidationSqlReturnsNoRowsOnSeededData()
    {
        var w = await CreateDedicatedAsync(postgres);
        var s = await NewSceneAsync(postgres, 100m, w);
        await NewTransferAsync(s);   // snapshot-bearing rows written by the new code
        await NewAdjustmentAsync(w);
        await using var connection = await OpenAsync(w);

        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '{MigrationId}'"""));
        var results = await RunValidationAsync(connection, MigrationValidationSql());
        Assert.True(results.Count >= 3, $"only {results.Count} validation statements parsed");
        Assert.All(results, r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s): {r.Sql}"));
    }

    [Fact]
    public async Task TransferAndAdjustmentCreatedByNewCode_CarryProductNameAndHsnSnapshots_AndKeepThemAfterTheProductIsRenamed()
    {
        var w = await CreateDedicatedAsync(postgres);
        var s = await NewSceneAsync(postgres, 100m, w);
        var (transfer, line) = await NewTransferAsync(s);
        var adjustment = await NewAdjustmentAsync(w);
        await using var connection = await OpenAsync(w);
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockTransferLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."Id" = '{line}' AND l."ProductName" = p."Name" """));
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockAdjustments" a JOIN "Products" p ON p."Id" = a."ProductId" WHERE a."Id" = '{adjustment}' AND a."ProductName" = p."Name" """));

        await ExecAsync(connection, $"""UPDATE "Products" SET "Name" = 'Renamed Pen P3' WHERE "Id" = '{w.ProductId}'""");
        var printed = await JsonAsync(await PrintAsync(w, "stock-transfer", transfer, preview: true));
        Assert.DoesNotContain("Renamed Pen P3", printed.GetRawText());   // AC37: the saved name
        var note = await JsonAsync(await PrintAsync(w, "stock-adjustment", adjustment, preview: true));
        Assert.DoesNotContain("Renamed Pen P3", note.GetRawText());
    }

    // ---- backfill 2026.12.04.005 ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Backfill_FillsLegacyTransferLinesAndAdjustments_ProductHsnElseSubcategoryHsn_IsIdempotent_ThenValidationPasses()
    {
        var w = await CreateDedicatedAsync(postgres);
        var s = await NewSceneAsync(postgres, 100m, w);
        var (_, withProductHsn) = await NewTransferAsync(s, 3m);
        var (_, withSubcategoryHsn) = await NewTransferAsync(s, 4m);
        var (_, withoutHsn) = await NewTransferAsync(s, 5m);
        var (_, current) = await NewTransferAsync(s, 6m);       // keeps its snapshot: untouched
        var legacyAdjustment = await NewAdjustmentAsync(w);
        var currentAdjustment = await NewAdjustmentAsync(w);

        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            var category = new ProductCategory { CompanyId = w.CompanyId, Id = Guid.NewGuid(), Code = "P3C", Name = "P3 category", CreatedAt = DateTime.UtcNow };
            var sub = new ProductSubcategory { CompanyId = w.CompanyId, Id = Guid.NewGuid(), CategoryId = category.Id, Code = "P3S", Name = "P3 subcategory", HsnCode = "4902", CreatedAt = DateTime.UtcNow };
            db.ProductCategories.Add(category);
            db.ProductSubcategories.Add(sub);
            var product = await db.Products.SingleAsync(p => p.Id == w.ProductId);
            product.CategoryId = category.Id;
            product.SubcategoryId = sub.Id;
            await db.SaveChangesAsync();
        }
        await using var connection = await OpenAsync(w);
        // make three lines and one adjustment look pre-P3, with the master as it is NOW (history has no earlier value): product HSN, subcategory HSN (product blank), neither
        await ExecAsync(connection, $"""UPDATE "StockTransferLines" SET "ProductName" = NULL, "HsnCode" = NULL WHERE "Id" IN ('{withProductHsn}', '{withSubcategoryHsn}', '{withoutHsn}')""");
        await ExecAsync(connection, $"""UPDATE "StockAdjustments" SET "ProductName" = NULL WHERE "Id" = '{legacyAdjustment}'""");
        var pending = await RunValidationAsync(connection, SnapshotValidationSql());
        Assert.Equal(3 + 1, pending.Sum(r => r.Rows));

        // 1) product HSN wins over the subcategory's
        await ExecAsync(connection, """UPDATE "Products" SET "HsnCode" = '4901' """ + $"""WHERE "Id" = '{w.ProductId}'""");
        await ExecAsync(connection, $"""UPDATE "StockTransferLines" SET "ProductName" = 'keep' WHERE "Id" IN ('{withSubcategoryHsn}', '{withoutHsn}')""");   // not selected in the first run
        var first = await BackfillScript.RunAsync(w.Host.Database, batchSize: 1, text: BackfillSql());
        Assert.Contains(first.Notices, n => n.Contains("StockTransferLines done: 1 rows set"));
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockTransferLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."Id" = '{withProductHsn}' AND l."ProductName" = p."Name" AND l."HsnCode" = '4901'"""));
        // 2) product without HSN -> the subcategory's; 3) neither -> NULL stays NULL. (A blank HSN cannot exist: CK_Products_HsnCode_Format.)
        await ExecAsync(connection, $"""UPDATE "Products" SET "HsnCode" = NULL WHERE "Id" = '{w.ProductId}'""");
        await ExecAsync(connection, $"""UPDATE "StockTransferLines" SET "ProductName" = NULL WHERE "Id" = '{withSubcategoryHsn}'""");
        var second = await BackfillScript.RunAsync(w.Host.Database, text: BackfillSql());
        Assert.Contains(second.Notices, n => n.Contains("StockTransferLines done: 1 rows set"));
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockTransferLines" WHERE "Id" = '{withSubcategoryHsn}' AND "HsnCode" = '4902' AND "ProductName" IS NOT NULL"""));
        await ExecAsync(connection, """UPDATE "ProductSubcategories" SET "HsnCode" = NULL WHERE "Code" = 'P3S'""");
        await ExecAsync(connection, $"""UPDATE "StockTransferLines" SET "ProductName" = NULL WHERE "Id" = '{withoutHsn}'""");
        await BackfillScript.RunAsync(w.Host.Database, text: BackfillSql());
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockTransferLines" WHERE "Id" = '{withoutHsn}' AND "HsnCode" IS NULL AND "ProductName" IS NOT NULL"""));
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockAdjustments" a JOIN "Products" p ON p."Id" = a."ProductId" WHERE a."Id" = '{legacyAdjustment}' AND a."ProductName" = p."Name" """));
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "StockTransferLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."Id" = '{current}' AND l."ProductName" = p."Name" """));   // written snapshot untouched
        _ = currentAdjustment;
        var rowsBefore = await ScalarAsync(connection, """SELECT (SELECT count(*) FROM "StockTransferLines") + (SELECT count(*) FROM "StockAdjustments")""");

        var again = await BackfillScript.RunAsync(w.Host.Database, text: BackfillSql());
        Assert.Contains(again.Notices, n => n.Contains("StockTransferLines done: 0 rows set"));
        Assert.Contains(again.Notices, n => n.Contains("StockAdjustments done: 0 rows set"));
        Assert.Equal(rowsBefore, await ScalarAsync(connection, """SELECT (SELECT count(*) FROM "StockTransferLines") + (SELECT count(*) FROM "StockAdjustments")"""));

        Assert.All(await RunValidationAsync(connection, SnapshotValidationSql()), r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s)"));
    }

    [Fact]
    public async Task Backfill_WhenTheSnapshotColumnsAreAbsent_IsANoOpWithoutError_AndTheValidationFileReturnsNoRows()
    {
        var w = await CreateDedicatedAsync(postgres);
        var s = await NewSceneAsync(postgres, 100m, w);
        await NewTransferAsync(s);
        await NewAdjustmentAsync(w);
        await using var connection = await OpenAsync(w);
        await ExecAsync(connection, """ALTER TABLE "StockTransferLines" DROP COLUMN "ProductName", DROP COLUMN "HsnCode" """);
        await ExecAsync(connection, """ALTER TABLE "StockAdjustments" DROP COLUMN "ProductName" """);

        var run = await BackfillScript.RunAsync(w.Host.Database, text: BackfillSql());

        Assert.Contains(run.Notices, n => n.Contains("nothing to do"));
        // the schema-guarded V__ file returns 0 rows (not 42703) on a schema without the columns
        Assert.All(await RunValidationAsync(connection, SnapshotValidationSql()), r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s)"));
    }

    // ---- the six P3 endpoints on Postgres ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task PrintingP3Documents_ByTheAuthorisedUser_Is200WithALogRow_ForEverySlug_AndTheReprintIsCopyTwo()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var w = s.W;
        var (transfer, _) = await NewTransferAsync(s);
        var (shipment, consignment, _) = await DispatchedAsync(s);
        var (_, _, sendBack) = await SentBackAsync(s);
        var documents = new (string Slug, Guid Id)[]
        {
            ("stock-transfer", transfer), ("shipment", shipment), ("consignment", consignment), ("send-back", sendBack),
            ("stock-adjustment", await NewDecreaseAsync(s)), ("expense", await NewExpenseAsync(w)),
        };
        Assert.Equal(Slugs.Order(), documents.Select(d => d.Slug).Order());

        foreach (var (slug, id) in documents)
        {
            var first = await PrintAsync(w, slug, id);
            Assert.True(first.StatusCode == HttpStatusCode.OK, $"{slug}: {(int)first.StatusCode}");
            var doc = await JsonAsync(first);
            Assert.Equal(1, doc.GetProperty("copyNo").GetInt32());
            Assert.NotEqual("Invoice", doc.GetProperty("layout").GetString());   // challan / voucher layout (PD-D42)
            Assert.Equal(1, await LogRowsAsync(w, id));
            var second = await JsonAsync(await PrintAsync(w, slug, id, PrintFormat.A5));
            Assert.Equal(2, second.GetProperty("copyNo").GetInt32());
            Assert.True(second.GetProperty("isReprint").GetBoolean(), slug);
            Assert.Equal(HttpStatusCode.OK, (await PrintAsync(w, slug, id, pdf: true)).StatusCode);
        }
    }

    [Fact]
    public async Task PrintingP3Documents_WithoutTheViewPermission_IsRefused_AndWritesNoLogRow()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var w = s.W;
        var (transfer, _) = await NewTransferAsync(s);
        var (shipment, consignment, _) = await DispatchedAsync(s);
        var (_, _, sendBack) = await SentBackAsync(s);
        var documents = new (string Slug, Guid Id)[]
        {
            ("stock-transfer", transfer), ("shipment", shipment), ("consignment", consignment), ("send-back", sendBack),
            ("stock-adjustment", await NewAdjustmentAsync(w)), ("expense", await NewExpenseAsync(w)),
        };
        var salesOnly = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");

        foreach (var (slug, id) in documents)
        {
            var response = await PrintAsync(w, slug, id, client: salesOnly);
            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{slug}: {(int)response.StatusCode}");
            var pdf = await PrintAsync(w, slug, id, client: salesOnly, pdf: true);
            Assert.True(pdf.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{slug} pdf: {(int)pdf.StatusCode}");
            Assert.Equal(0, await LogRowsAsync(w, id));
        }
    }

    [Fact]
    public async Task PrintingConsignmentAndSendBack_ByABranchThatDoesNotSeeThem_Is404Or403_AndWritesNoLogRow()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var w = s.W;
        var r = await RestrictedUserWorld.GetWorldAsync(postgres);
        var (_, consignment, sendBack) = await SentBackAsync(s);
        var outsider = await BranchUserAsync(r, s.B, "Shipments.View", "StockTransfers.Receive", "StockTransfers.View");
        var receiver = await BranchUserAsync(r, s.A, "Shipments.View", "StockTransfers.Receive");

        foreach (var (slug, id) in new[] { ("consignment", consignment), ("send-back", sendBack) })
        {
            var response = await PrintAsync(w, slug, id, client: outsider.Client, branch: s.B);
            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{slug}: {(int)response.StatusCode}");
            Assert.Equal(0, await LogRowsAsync(w, id));
        }
        // the destination that counted the consignment does see (and may print) it
        Assert.Equal(HttpStatusCode.OK, (await PrintAsync(w, "consignment", consignment, client: receiver.Client, branch: s.A)).StatusCode);
        Assert.Equal(1, await LogRowsAsync(w, consignment));
    }

    [Fact]
    public async Task PrintingP3Documents_OnThermal_Is400OnFormat_AndWritesNoLogRow()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var w = s.W;
        var (transfer, _) = await NewTransferAsync(s);
        var (shipment, consignment, _) = await DispatchedAsync(s);
        var (_, _, sendBack) = await SentBackAsync(s);
        var documents = new (string Slug, Guid Id)[]
        {
            ("stock-transfer", transfer), ("shipment", shipment), ("consignment", consignment), ("send-back", sendBack),
            ("stock-adjustment", await NewAdjustmentAsync(w)), ("expense", await NewExpenseAsync(w)),
        };

        foreach (var (slug, id) in documents)
        {
            var response = await PrintAsync(w, slug, id, PrintFormat.T80);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("format", await ErrorFieldsAsync(response));
            Assert.Equal(0, await LogRowsAsync(w, id));
        }
    }

    [Fact]
    public async Task ConsignmentChallan_HidesTheValueFromADestinationOnlyReader_AndShowsItToTheSourceReader()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var w = s.W;
        var r = await RestrictedUserWorld.GetWorldAsync(postgres);
        var (_, consignment, _) = await DispatchedAsync(s);
        var source = await BranchUserAsync(r, s.Src, "Shipments.View");
        var destination = await BranchUserAsync(r, s.A, "Shipments.View", "StockTransfers.Receive");

        var admin = await PrintAsync(w, "consignment", consignment, preview: true);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.True(Visible(await JsonAsync(admin)), "company-level reader sees the dispatch cost");   // ChallanShowValue defaults on
        var fromSource = await JsonAsync(await PrintAsync(w, "consignment", consignment, client: source.Client, branch: s.Src, preview: true));
        Assert.True(Visible(fromSource), "source-branch reader sees the dispatch cost");
        var atDestination = await PrintAsync(w, "consignment", consignment, client: destination.Client, branch: s.A, preview: true);
        Assert.Equal(HttpStatusCode.OK, atDestination.StatusCode);
        var hidden = await JsonAsync(atDestination);
        Assert.False(Visible(hidden), "AC36: a destination-only reader gets no Rate / Value column");   // challan value hidden
        Assert.Equal(0m, hidden.GetProperty("totals").GetProperty("net").GetDecimal());
    }

    [Fact]
    public async Task CompanyLevelOnlyShipment_IsA404ForABranchUser_AndPrintsForACompanyWideUser()
    {
        var s = await NewSceneAsync(postgres, 0m);
        var w = s.W;
        var r = await RestrictedUserWorld.GetWorldAsync(postgres);
        var warehouse = await SendAsync(w.Admin, HttpMethod.Post, "/api/v1/warehouses", new CreateWarehouseRequest("PC" + Guid.NewGuid().ToString("N")[..6], "Central print warehouse", null));
        var centralLocation = (await OkAsync(warehouse)).GetProperty("stockLocationId").GetGuid();
        var central = IdOf(await JsonAsync(await CreateShipmentAsync(s, sourceStore: centralLocation)));
        var branchUser = await BranchUserAsync(r, s.Src, "Shipments.View");

        var response = await PrintAsync(w, "shipment", central, client: branchUser.Client, branch: s.Src);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await LogRowsAsync(w, central));
        var admin = await PrintAsync(w, "shipment", central);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);   // the company header stands in for the branch (PD-D42)
        Assert.Equal(1, await LogRowsAsync(w, central));
    }

    [Fact]
    public async Task ShipmentWhoseSourceLocationIsHiddenFromTheCaller_Is404ToPrint_LikeTheReadApi_AndWritesNoLogRow()
    {
        // The shipment is tagged with the user's own branch (so the branch filter passes) but leaves a company warehouse, which the read API hides from branch users (FI-D32, IsShipmentSourceVisible).
        var s = await NewSceneAsync(postgres, 0m);
        var w = s.W;
        var r = await RestrictedUserWorld.GetWorldAsync(postgres);
        var warehouse = await SendAsync(w.Admin, HttpMethod.Post, "/api/v1/warehouses", new CreateWarehouseRequest("HS" + Guid.NewGuid().ToString("N")[..6], "Hidden source warehouse", null));
        var centralLocation = (await OkAsync(warehouse)).GetProperty("stockLocationId").GetGuid();
        var hidden = IdOf(await JsonAsync(await CreateShipmentAsync(s, sourceStore: centralLocation)));
        var visible = IdOf(await NewShipmentAsync(s));   // from the branch's own store
        var branchUser = await BranchUserAsync(r, s.Src, "Shipments.View");

        Assert.Equal(HttpStatusCode.NotFound, (await GetShipmentAsync(s, hidden, branchUser.Client)).StatusCode);   // the read API says 404 ...
        Assert.Equal(HttpStatusCode.NotFound, (await PrintAsync(w, "shipment", hidden, client: branchUser.Client, branch: s.Src)).StatusCode);   // ... and so does print
        Assert.Equal(HttpStatusCode.NotFound, (await PrintAsync(w, "shipment", hidden, client: branchUser.Client, branch: s.Src, pdf: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PrintAsync(w, "shipment", hidden, client: branchUser.Client, branch: s.Src, preview: true)).StatusCode);
        Assert.Equal(0, await LogRowsAsync(w, hidden));

        Assert.Equal(HttpStatusCode.OK, (await PrintAsync(w, "shipment", visible, client: branchUser.Client, branch: s.Src)).StatusCode);   // a visible source still prints
        Assert.Equal(1, await LogRowsAsync(w, visible));
    }

    [Fact]
    public async Task LegacyDispatchedTransfer_PrintsAsAChallan_AndAnUndispatchedOneAsARequestWithoutValue()
    {
        var s = await NewSceneAsync(postgres, 100m);
        var w = s.W;
        var request = await RequestAsync(s, s.AStore, 10m);
        var transfer = IdOf(request);
        var asRequest = await JsonAsync(await PrintAsync(w, "stock-transfer", transfer, preview: true));
        Assert.Equal("Stock Transfer Request", asRequest.GetProperty("title").GetString());
        Assert.False(Visible(asRequest));

        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            var lines = request.GetProperty("lines").EnumerateArray().Select(l => new DispatchStockTransferLineInput(l.GetProperty("id").GetGuid(), s.Pc, 10m)).ToList();
            await LegacyTransferSeed.DispatchAsync(db, w.AdminId, transfer, lines);   // the pre-cut-over state (FI-D3)
        }
        var challan = await JsonAsync(await PrintAsync(w, "stock-transfer", transfer, preview: true));
        Assert.Equal("Delivery Challan – Stock Transfer", challan.GetProperty("title").GetString());
        Assert.True(Visible(challan));
    }
}

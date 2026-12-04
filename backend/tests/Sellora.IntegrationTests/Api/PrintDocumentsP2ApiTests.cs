using System.Net;
using Npgsql;
using Sellora.Api.Contracts;
using Sellora.Domain.Printing;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// print-documents P2 on real PostgreSQL (docs/features/print-documents.md "P2 design", AC27, AC32, AC33): the <c>AddPrintSnapshotsP2</c> migration and its validation SQL, the post-deploy backfill
/// <c>2026.12.04.003</c> (fills, idempotent, no-op when the columns are absent) with <c>V__print-documents-p2-snapshot.sql</c>, and the P2 print endpoints over HTTP.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PrintDocumentsP2ApiTests(PostgresFixture postgres)
{
    private const string MigrationId = "20261204041617_AddPrintSnapshotsP2";
    private const string BackfillFile = "2026.12.04.003__print-documents-p2-snapshot-backfill.sql";
    private const string ValidationFile = "V__print-documents-p2-snapshot.sql";

    private static string MigrationValidationSql() =>
        File.ReadAllText(BackfillScript.RepoPath("backend", "src", "Sellora.Infrastructure", "Data", "Migrations", "Sql", MigrationId + ".validation.sql"));

    private static string BackfillSql() => File.ReadAllText(BackfillScript.RepoPath("backend", "db", "scripts", BackfillFile));

    private static string SnapshotValidationSql() => File.ReadAllText(BackfillScript.RepoPath("backend", "db", "validation", ValidationFile));

    /// <summary>Runs every statement of a validation file (comment lines dropped, one statement per line or per terminated block) and returns the row counts.</summary>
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

    private static async Task<Guid> PurchaseIdAsync(BranchApiWorld w, decimal qty = 3m)
    {
        var response = await w.PurchaseAsync(null, qty: qty);
        Check(response, "purchase");
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task AddPrintSnapshotsP2_IsApplied_AndItsValidationSqlReturnsNoRowsOnSeededData()
    {
        var w = await CreateDedicatedAsync(postgres);
        await PurchaseIdAsync(w); // a snapshot-bearing purchase written by the new code
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();

        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '{MigrationId}'"""));
        var results = await RunValidationAsync(connection, MigrationValidationSql());
        Assert.True(results.Count >= 3, $"only {results.Count} validation statements parsed");
        Assert.All(results, r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s): {r.Sql}"));
    }

    [Fact]
    public async Task PurchaseCreatedByNewCode_CarriesSupplierAndProductSnapshots_AndKeepsThemAfterTheSupplierIsRenamed()
    {
        var w = await CreateDedicatedAsync(postgres);
        var id = await PurchaseIdAsync(w);
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        var original = await ScalarAsync(connection, $"""SELECT count(*) FROM "PurchaseOrders" o JOIN "Suppliers" s ON s."Id" = o."SupplierId" WHERE o."Id" = '{id}' AND o."SupplierName" = s."Name" """);
        Assert.Equal(1L, original);

        await ExecAsync(connection, $"""UPDATE "Suppliers" SET "Name" = 'Renamed Supplier' WHERE "Id" = '{w.SupplierId}'""");
        var options = await JsonAsync(await w.SendAsync(HttpMethod.Post, $"/api/v1/print/purchase/{id}", new PrintRequest(PrintFormat.A4, null, true)));
        Assert.DoesNotContain("Renamed Supplier", options.GetRawText()); // AC27: the GRN shows the saved name
    }

    [Fact]
    public async Task Backfill_FillsLegacyPurchasesAndLines_IsIdempotent_AndLeavesWrittenSnapshotsAlone_ThenValidationPasses()
    {
        var w = await CreateDedicatedAsync(postgres);
        var legacy = await PurchaseIdAsync(w);
        var current = await PurchaseIdAsync(w);
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        // make the first purchase look pre-P2, then rename the masters: history has no earlier value, so the backfill copies the CURRENT names
        await ExecAsync(connection, $"""UPDATE "PurchaseOrders" SET "SupplierName" = NULL, "SupplierGstin" = NULL, "SupplierCity" = NULL, "SupplierStateName" = NULL WHERE "Id" = '{legacy}'""");
        await ExecAsync(connection, $"""UPDATE "PurchaseOrderLines" SET "ProductName" = NULL WHERE "PurchaseOrderId" = '{legacy}'""");
        await ExecAsync(connection, $"""UPDATE "Suppliers" SET "Name" = 'Backfill Supplier' WHERE "Id" = '{w.SupplierId}'""");
        var pending = await RunValidationAsync(connection, SnapshotValidationSql());
        Assert.Equal(1 + 1, pending.Sum(r => r.Rows)); // one purchase + one line, before the script

        var first = await BackfillScript.RunAsync(w.Host.Database, batchSize: 1, text: BackfillSql());
        Assert.Contains(first.Notices, n => n.Contains("PurchaseOrders done"));

        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "PurchaseOrders" WHERE "Id" = '{legacy}' AND "SupplierName" = 'Backfill Supplier'"""));
        Assert.Equal(1L, await ScalarAsync(connection, $"""SELECT count(*) FROM "PurchaseOrderLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."PurchaseOrderId" = '{legacy}' AND l."ProductName" = p."Name" """));
        Assert.Equal(0L, await ScalarAsync(connection, $"""SELECT count(*) FROM "PurchaseOrders" WHERE "Id" = '{current}' AND "SupplierName" = 'Backfill Supplier'""")); // already snapshotted: untouched
        var rowsBefore = await ScalarAsync(connection, """SELECT (SELECT count(*) FROM "PurchaseOrders") + (SELECT count(*) FROM "PurchaseOrderLines")""");

        var second = await BackfillScript.RunAsync(w.Host.Database, text: BackfillSql());
        Assert.Contains(second.Notices, n => n.Contains("PurchaseOrders done: 0 rows set"));
        Assert.Equal(rowsBefore, await ScalarAsync(connection, """SELECT (SELECT count(*) FROM "PurchaseOrders") + (SELECT count(*) FROM "PurchaseOrderLines")"""));

        Assert.All(await RunValidationAsync(connection, SnapshotValidationSql()), r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s)"));
    }

    [Fact]
    public async Task Backfill_WhenTheSnapshotColumnsAreAbsent_IsANoOpWithoutError()
    {
        var w = await CreateDedicatedAsync(postgres);
        await PurchaseIdAsync(w);
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        await ExecAsync(connection, """ALTER TABLE "PurchaseOrders" DROP COLUMN "SupplierName", DROP COLUMN "SupplierGstin", DROP COLUMN "SupplierCity", DROP COLUMN "SupplierStateName" """);
        await ExecAsync(connection, """ALTER TABLE "PurchaseOrderLines" DROP COLUMN "ProductName" """);

        var run = await BackfillScript.RunAsync(w.Host.Database, text: BackfillSql());

        Assert.Contains(run.Notices, n => n.Contains("nothing to do"));
        // the schema-guarded V__ file returns 0 rows (not 42703) on a schema without the columns
        Assert.All(await RunValidationAsync(connection, SnapshotValidationSql()), r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s)"));
    }

    [Fact]
    public async Task PrintingP2Documents_WithoutTheViewPermission_Is403_AndWritesNoLogRow()
    {
        var w = await CreateDedicatedAsync(postgres);
        var purchaseId = await PurchaseIdAsync(w);
        var purchase = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/purchases/{purchaseId}"));
        var sale = await JsonAsync(await w.SaleAsync(null, qty: 2m));
        var salesReturn = await JsonAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/sales-returns",
            new CreateSaleReturnRequest(sale.GetProperty("id").GetGuid(), Today, null, [new SaleReturnLineRequest(sale.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 1m)])));
        var purchaseReturn = await JsonAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/purchase-returns",
            new CreatePurchaseReturnRequest(purchaseId, Today, null, [new PurchaseReturnLineRequest(purchase.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 1m)])));
        var salesOnly = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");
        var purchaseOnly = await w.Host.LimitedClientAsync(w.Admin, "Purchase.View");

        var attempts = new (string Slug, Guid Id, HttpClient Client)[]
        {
            ("purchase", purchaseId, salesOnly),
            ("purchase-return", purchaseReturn.GetProperty("id").GetGuid(), salesOnly),
            ("sales-return", salesReturn.GetProperty("id").GetGuid(), purchaseOnly),
        };
        foreach (var (slug, id, client) in attempts)
        {
            var response = await w.SendAsync(HttpMethod.Post, $"/api/v1/print/{slug}/{id}", new PrintRequest(PrintFormat.A4, null, false), client: client);
            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{slug}: {(int)response.StatusCode}");
            var pdf = await w.SendAsync(HttpMethod.Post, $"/api/v1/print/{slug}/{id}/pdf", new PrintRequest(PrintFormat.A4, null, false), client: client);
            Assert.True(pdf.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{slug} pdf: {(int)pdf.StatusCode}");
        }

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(0, db.PrintLogs.Count());
    }

    [Fact]
    public async Task PrintingP2Documents_ByTheAuthorisedUser_LogsAndTheReprintIsCopyTwo()
    {
        var w = await CreateDedicatedAsync(postgres);
        var purchaseId = await PurchaseIdAsync(w);
        var purchase = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/purchases/{purchaseId}"));
        var purchaseReturn = await JsonAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/purchase-returns",
            new CreatePurchaseReturnRequest(purchaseId, Today, null, [new PurchaseReturnLineRequest(purchase.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 1m)])));
        var sale = await JsonAsync(await w.SaleAsync(null, qty: 2m));
        var salesReturn = await JsonAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/sales-returns",
            new CreateSaleReturnRequest(sale.GetProperty("id").GetGuid(), Today, null, [new SaleReturnLineRequest(sale.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 1m)])));

        foreach (var (slug, id) in new[] { ("purchase", purchaseId), ("purchase-return", purchaseReturn.GetProperty("id").GetGuid()), ("sales-return", salesReturn.GetProperty("id").GetGuid()) })
        {
            var body = new PrintRequest(PrintFormat.A4, null, false);
            var first = await w.SendAsync(HttpMethod.Post, $"/api/v1/print/{slug}/{id}", body);
            var second = await w.SendAsync(HttpMethod.Post, $"/api/v1/print/{slug}/{id}", body);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(1, (await JsonAsync(first)).GetProperty("copyNo").GetInt32());
            var reprint = await JsonAsync(second);
            Assert.Equal(2, reprint.GetProperty("copyNo").GetInt32());
            Assert.True(reprint.GetProperty("isReprint").GetBoolean(), slug);
        }
    }

    [Fact]
    public async Task PurchaseReturn_PrintedOnThermal_Is400OnFormat_AndWritesNoLogRow()
    {
        var w = await CreateDedicatedAsync(postgres);
        var purchaseId = await PurchaseIdAsync(w);
        var purchase = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/purchases/{purchaseId}"));
        var purchaseReturn = await JsonAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/purchase-returns",
            new CreatePurchaseReturnRequest(purchaseId, Today, null, [new PurchaseReturnLineRequest(purchase.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 1m)])));
        var id = purchaseReturn.GetProperty("id").GetGuid();

        var response = await w.SendAsync(HttpMethod.Post, $"/api/v1/print/purchase-return/{id}", new PrintRequest(PrintFormat.T80, null, false));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("format", await ErrorFieldsAsync(response));
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(0, db.PrintLogs.Count());
    }
}

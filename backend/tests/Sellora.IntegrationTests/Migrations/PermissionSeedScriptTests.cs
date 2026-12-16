using Sellora.Domain.Permissions;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>Phase 4 O-4 on PostgreSQL — backend/db/repeatable/R__seed-permissions.sql runs cleanly, twice, leaves operator edits alone, adds only missing codes, and its result equals PermissionCatalog (V5 stays empty).</summary>
[Collection(PostgresCollection.Name)]
public class PermissionSeedScriptTests(PostgresFixture postgres)
{
    private static string Script => File.ReadAllText(PermissionScriptPath());

    private static string PermissionScriptPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "db", "repeatable", "R__seed-permissions.sql");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("backend/db/repeatable/R__seed-permissions.sql not found above " + AppContext.BaseDirectory);
    }

    private static string V5 => $"""
        SELECT c FROM unnest(ARRAY[{string.Join(",", PermissionCatalog.All.Select(p => $"'{p.Code.Replace("'", "''")}'"))}]) c WHERE c NOT IN (SELECT "Code" FROM "Permissions")
        """;

    private static async Task<List<string>> RowsAsync(TestDatabase database) =>
        await QueryAsync(database, """SELECT "Code" || '|' || "Module" || '|' || "Action" || '|' || "Description" FROM "Permissions" ORDER BY "Code" """, r => r.GetString(0));

    private static List<string> CatalogueRows() =>
        PermissionCatalog.All.Select(p => $"{p.Code}|{p.Module}|{p.Action}|{p.Description}").OrderBy(r => r, StringComparer.Ordinal).ToList();

    [Fact]
    public async Task Script_OnAnEmptyPermissionsTable_InsertsExactlyTheCatalogue()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        // Phase 7: the AddScopedRoles migration itself inserts the four new codes (Company.Users.AssignRoles, Branch.Roles.*, Branch.Users.AssignRoles); start from a truly empty table.
        // Phase 9: AddStockTransfers inserts the seven StockTransfers.* codes as well (4 + 7); Phase 8: AddProductCategoryMasters adds Inventory.Categories (4 + 7 + 1); Phase 07: AddCashBankFundingAndReversal adds CashBank.Fund and CashBank.Reverse (4 + 7 + 1 + 2); Phase 04: AddShipmentsConsignmentsAndReservations adds Shipments.View/Plan/Load and Reservations.Release (4 + 7 + 1 + 2 + 4); Phase 06: AddReceiptApprovalAndDispositions adds StockTransfers.ApproveReceipt (4 + 7 + 1 + 2 + 4 + 1); TP-1: AddTaxProfiles adds Tax.View, Tax.Manage and Sales.BillDiscount (4 + 7 + 1 + 2 + 4 + 1 + 3).
        // TP-5a: PrepareTaxHistoryBackfill adds Reports.Tax (22 + 1); FI-D50: AddTransferRequesterApproval adds StockTransfers.ApproveRequest (23 + 1); Notifications N3: AddAnnouncements adds Notifications.Announce (24 + 1); AI assist: AddAiAssist adds Ai.Assist (25 + 1); payment gateway: AddPaymentGateway adds Payments.GatewayManage (26 + 1).
        Assert.Equal(27L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" """));
        await ExecuteAsync(database, """DELETE FROM "Permissions" """);
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" """));

        await ExecuteAsync(database, Script);

        Assert.Equal(CatalogueRows(), (await RowsAsync(database)).OrderBy(r => r, StringComparer.Ordinal).ToList());
        Assert.Empty(await QueryAsync(database, V5, r => r.GetString(0)));
        Assert.Equal(PermissionCatalog.All.Count, await ScalarAsync<long>(database, """SELECT COUNT(DISTINCT "Id") FROM "Permissions" """));
    }

    [Fact]
    public async Task Script_RunTwice_SecondRunChangesNothing_IdsStable()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await ExecuteAsync(database, Script);
        var ids = await QueryAsync(database, """SELECT "Id"::text || ':' || "Code" FROM "Permissions" ORDER BY "Code" """, r => r.GetString(0));

        await ExecuteAsync(database, Script);

        Assert.Equal(ids, await QueryAsync(database, """SELECT "Id"::text || ':' || "Code" FROM "Permissions" ORDER BY "Code" """, r => r.GetString(0)));
        Assert.Equal(PermissionCatalog.All.Count, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" """));
    }

    [Fact]
    public async Task Script_WhenOnlyPhase4CodesAreMissing_AddsJustThoseAndKeepsEditsAndRoleGrants()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await ExecuteAsync(database, Script);
        await ExecuteAsync(database, """DELETE FROM "Permissions" WHERE "Code" LIKE 'Company.Warehouses.%' OR "Code" LIKE 'Company.Vehicles.%'""");
        await ExecuteAsync(database, """UPDATE "Permissions" SET "Description" = 'operator wording' WHERE "Code" = 'Users.View'""");
        Assert.Equal(8, (await QueryAsync(database, V5, r => r.GetString(0))).Count);
        var untouched = await ScalarAsync<string>(database, """SELECT "Id"::text FROM "Permissions" WHERE "Code" = 'Users.View'""");

        await ExecuteAsync(database, Script);

        Assert.Empty(await QueryAsync(database, V5, r => r.GetString(0)));
        Assert.Equal("operator wording", await ScalarAsync<string>(database, """SELECT "Description" FROM "Permissions" WHERE "Code" = 'Users.View'"""));
        Assert.Equal(untouched, await ScalarAsync<string>(database, """SELECT "Id"::text FROM "Permissions" WHERE "Code" = 'Users.View'"""));
        Assert.Equal(PermissionCatalog.All.Count, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" """));
    }

    [Fact]
    public async Task Script_AfterTheMigration_KeepsTheMigrationsIdsForTheFourPhase7Codes_AndDuplicatesNothing()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        string[] codes = ["Company.Users.AssignRoles", "Branch.Roles.View", "Branch.Roles.Manage", "Branch.Users.AssignRoles",
            "StockTransfers.View", "StockTransfers.Create", "StockTransfers.Approve", "StockTransfers.Dispatch", "StockTransfers.Receive", "StockTransfers.Cancel", "StockTransfers.Resolve", "Inventory.Categories", "CashBank.Fund", "CashBank.Reverse", "Reports.Tax", "Shipments.View", "Shipments.Plan", "Shipments.Load", "Reservations.Release", "StockTransfers.ApproveReceipt", "Tax.View", "Tax.Manage", "Sales.BillDiscount", "StockTransfers.ApproveRequest", "Notifications.Announce", "Ai.Assist", "Payments.GatewayManage"];
        var fromMigration = await QueryAsync(database, """SELECT "Code", "Id"::text FROM "Permissions" ORDER BY 1""", r => (r.GetString(0), r.GetString(1)));
        Assert.Equal(codes.Order(), fromMigration.Select(x => x.Item1).Order());

        await ExecuteAsync(database, Script);

        var after = await QueryAsync(database, """SELECT "Code", "Id"::text FROM "Permissions" WHERE "Code" IN ('Company.Users.AssignRoles', 'Branch.Roles.View', 'Branch.Roles.Manage', 'Branch.Users.AssignRoles', 'StockTransfers.View', 'StockTransfers.Create', 'StockTransfers.Approve', 'StockTransfers.Dispatch', 'StockTransfers.Receive', 'StockTransfers.Cancel', 'StockTransfers.Resolve', 'Inventory.Categories', 'CashBank.Fund', 'CashBank.Reverse', 'Reports.Tax', 'Shipments.View', 'Shipments.Plan', 'Shipments.Load', 'Reservations.Release', 'StockTransfers.ApproveReceipt', 'Tax.View', 'Tax.Manage', 'Sales.BillDiscount', 'StockTransfers.ApproveRequest', 'Notifications.Announce', 'Ai.Assist', 'Payments.GatewayManage') ORDER BY 1""", r => (r.GetString(0), r.GetString(1)));
        Assert.Equal(fromMigration, after); // one row per code, the migration's id (ON CONFLICT (Code) DO NOTHING in both)
        Assert.Equal(PermissionCatalog.All.Count, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" """));
        Assert.Equal(CatalogueRows(), (await RowsAsync(database)).OrderBy(r => r, StringComparer.Ordinal).ToList());
        Assert.Empty(await QueryAsync(database, V5, r => r.GetString(0)));
    }

    [Fact]
    public async Task Script_GrantsNothingToRoles()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var before = await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "RolePermissions" """);

        await ExecuteAsync(database, Script);

        Assert.Equal(before, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "RolePermissions" """));
    }
}

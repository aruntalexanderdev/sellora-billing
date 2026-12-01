using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// FI-D57 <c>AddReturnLegsAndCrates</c>: additive. A shipment can name the outbound vehicle leg it returns on (company-scoped FK, at most one live return
/// per leg, cancelled ones never count); consignment crate counts are never negative; existing rows keep NULLs; Down drops it all.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddReturnLegsAndCratesMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261201045230_SplitConsignmentsByVehicle";
    private const string This = "20261201082848_AddReturnLegsAndCrates";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";
    private static readonly string User = G(12), D1 = G(0xd001), S1 = G(0xa001), SV1 = G(0xa101), C1 = G(0xb001);

    private static string ShipmentSql(string id, string no, string returnOf = "NULL", bool cancelled = false) => $"""
        INSERT INTO "Shipments" ("CompanyId", "Id", "ShipmentNo", "BranchId", "SourceLocationId", "Status", "TransportMode", "TransportVia", "ProviderName", "CreatedAt", "CreatedByUserId",
            "CancelledAt", "CancelledByUserId", "CancellationReason"{(returnOf == "NULL" ? "" : ", \"ReturnOfShipmentVehicleId\"")})
        VALUES ('{DefaultCompany}', '{id}', '{no}', '{DefaultBranch}', '{DefaultStore}', '{(cancelled ? "Cancelled" : "Draft")}', 'Road', 'ExternalProvider', 'Carrier', now(), '{User}',
            {(cancelled ? $"now(), '{User}', 'x'" : "NULL, NULL, NULL")}{(returnOf == "NULL" ? "" : $", {returnOf}")});
        """;

    private async Task<TestDatabase> SeededAtPreviousAsync()
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, Previous);
        await ExecuteAsync(database, $"""
            INSERT INTO "StockLocations" ("Id", "CompanyId", "BranchId", "LocationType", "Code", "Name", "IsActive", "CreatedAt")
            VALUES ('{D1}', '{DefaultCompany}', NULL, 'CompanyWarehouse', 'DST-1', 'DST-1', true, now());
            """ + ShipmentSql(S1, "SHP-0001") + $"""
            INSERT INTO "ShipmentVehicles" ("CompanyId", "Id", "ShipmentId", "Sequence", "ExternalVehicleNumber", "CreatedAt") VALUES ('{DefaultCompany}', '{SV1}', '{S1}', 1, 'KA-01', now());
            INSERT INTO "Consignments" ("CompanyId", "Id", "ShipmentId", "ConsignmentNo", "DestinationLocationId", "ShipmentVehicleId", "Status", "CreatedAt", "CreatedByUserId")
            VALUES ('{DefaultCompany}', '{C1}', '{S1}', 'CON-0001', '{D1}', '{SV1}', 'Planned', now(), '{User}');
            """);
        return database;
    }

    [Fact]
    public async Task Up_LinksAReturnToItsOutboundLeg_OneLivePerLeg_AndCratesAreNeverNegative()
    {
        await using var database = await SeededAtPreviousAsync();
        await MigrateToAsync(database, This);

        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Consignments" WHERE "CratesOut" IS NOT NULL OR "CratesBack" IS NOT NULL"""));
        await ExecuteAsync(database, ShipmentSql(G(0xa002), "SHP-0002", $"'{SV1}'"));
        await AssertRaisesAsync(() => ExecuteAsync(database, ShipmentSql(G(0xa003), "SHP-0003", $"'{SV1}'")), "IX_Shipments_ReturnOfShipmentVehicleId_Live");
        await ExecuteAsync(database, ShipmentSql(G(0xa004), "SHP-0004", $"'{SV1}'", cancelled: true));           // cancelled returns never count
        await AssertRaisesAsync(() => ExecuteAsync(database, ShipmentSql(G(0xa005), "SHP-0005", $"'{G(0xdead)}'")), "FK_Shipments_ShipmentVehicles_ReturnOf");

        await ExecuteAsync(database, $"""UPDATE "Consignments" SET "CratesOut" = 10, "CratesBack" = 0 WHERE "Id" = '{C1}'""");
        await AssertRaisesAsync(() => ExecuteAsync(database, $"""UPDATE "Consignments" SET "CratesBack" = -1 WHERE "Id" = '{C1}'"""), "CK_Consignments_Crates_NonNegative");
    }

    [Fact]
    public async Task Down_DropsTheColumns()
    {
        await using var database = await SeededAtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, ShipmentSql(G(0xa002), "SHP-0002", $"'{SV1}'"));
        await MigrateToAsync(database, Previous);
        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM information_schema.columns
            WHERE table_name IN ('Shipments', 'Consignments') AND column_name IN ('ReturnOfShipmentVehicleId', 'CratesOut', 'CratesBack')
            """));
    }
}

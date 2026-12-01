using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// FI-D56 <c>SplitConsignmentsByVehicle</c>: the one-consignment-per-destination index is replaced by one per destination per vehicle leg plus at most one
/// without a leg; existing rows survive; cancelled rows never count; Down refuses while a destination is split and restores the old index otherwise.
/// </summary>
[Collection(PostgresCollection.Name)]
public class SplitConsignmentsByVehicleMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261130095503_AddConsignmentArrivalTracking";
    private const string This = "20261201045230_SplitConsignmentsByVehicle";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";
    private static readonly string User = G(12), D1 = G(0xd001), S1 = G(0xa001), SV1 = G(0xa101), SV2 = G(0xa102);

    private static string ShipmentSql(string id) => $"""
        INSERT INTO "Shipments" ("CompanyId", "Id", "ShipmentNo", "BranchId", "SourceLocationId", "Status", "TransportMode", "TransportVia", "ProviderName", "CreatedAt", "CreatedByUserId")
        VALUES ('{DefaultCompany}', '{id}', 'SHP-0001', '{DefaultBranch}', '{DefaultStore}', 'Draft', 'Road', 'ExternalProvider', 'Carrier', now(), '{User}');
        """;

    private static string LegSql(string id, int seq, string number) => $"""
        INSERT INTO "ShipmentVehicles" ("CompanyId", "Id", "ShipmentId", "Sequence", "ExternalVehicleNumber", "CreatedAt")
        VALUES ('{DefaultCompany}', '{id}', '{S1}', {seq}, '{number}', now());
        """;

    private static string ConsignmentSql(int n, string leg = "NULL", bool cancelled = false) => $"""
        INSERT INTO "Consignments" ("CompanyId", "Id", "ShipmentId", "ConsignmentNo", "DestinationLocationId", "ShipmentVehicleId", "Status", "CreatedAt", "CreatedByUserId", "CancelledAt", "CancelledByUserId")
        VALUES ('{DefaultCompany}', '{G(0xb000 + n)}', '{S1}', 'CON-{n:0000}', '{D1}', {leg}, '{(cancelled ? "Cancelled" : "Planned")}', now(), '{User}',
                {(cancelled ? $"now(), '{User}'" : "NULL, NULL")});
        """;

    private async Task<TestDatabase> SeededAtPreviousAsync()
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, Previous); // past AddTaxProfiles: MigrateToAsync prepares the fixture's country first
        await ExecuteAsync(database, $"""
            INSERT INTO "StockLocations" ("Id", "CompanyId", "BranchId", "LocationType", "Code", "Name", "IsActive", "CreatedAt")
            VALUES ('{D1}', '{DefaultCompany}', NULL, 'CompanyWarehouse', 'DST-1', 'DST-1', true, now());
            """ + ShipmentSql(S1) + LegSql(SV1, 1, "KA-01") + LegSql(SV2, 2, "KA-02"));
        await ExecuteAsync(database, ConsignmentSql(1, $"'{SV1}'"));                 // existing row: one consignment for D1 on leg 1
        return database;
    }

    [Fact]
    public async Task Up_AllowsOneConsignmentPerDestinationPerVehicle_AndOneUnassigned_ExistingRowsKept()
    {
        await using var database = await SeededAtPreviousAsync();
        await AssertRaisesAsync(() => ExecuteAsync(database, ConsignmentSql(2, $"'{SV2}'")), "IX_Consignments_ShipmentId_Destination_Active"); // before: split refused

        await MigrateToAsync(database, This);
        Assert.Equal(1L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Consignments" """));

        await ExecuteAsync(database, ConsignmentSql(2, $"'{SV2}'"));                                                     // same destination, other van
        await AssertRaisesAsync(() => ExecuteAsync(database, ConsignmentSql(3, $"'{SV2}'")), "IX_Consignments_Shipment_Destination_Vehicle_Active");
        await ExecuteAsync(database, ConsignmentSql(4));                                                                 // one without a van
        await AssertRaisesAsync(() => ExecuteAsync(database, ConsignmentSql(5)), "IX_Consignments_Shipment_Destination_Unassigned_Active");
        await ExecuteAsync(database, ConsignmentSql(6, $"'{SV2}'", cancelled: true) + ConsignmentSql(7, cancelled: true)); // cancelled rows never count
    }

    [Fact]
    public async Task Down_RefusesWhileADestinationIsSplit_ThenRestoresTheOldIndex()
    {
        await using var database = await SeededAtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, ConsignmentSql(2, $"'{SV2}'"));

        await AssertRaisesAsync(() => MigrateToAsync(database, Previous), "split across vehicles");

        await ExecuteAsync(database, $"""UPDATE "Consignments" SET "Status" = 'Cancelled', "CancelledAt" = now(), "CancelledByUserId" = '{User}' WHERE "Id" = '{G(0xb002)}'""");
        await MigrateToAsync(database, Previous);
        await AssertRaisesAsync(() => ExecuteAsync(database, ConsignmentSql(3, $"'{SV2}'")), "IX_Consignments_ShipmentId_Destination_Active");
    }
}

using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// FI-D58 <c>AddConsignmentSendBacks</c>: additive. Existing consignment lines get zero earmarks; an earmark never exceeds what is still open in its bucket;
/// send-backs carry only damaged / rejected quantity with consistent status stamps; Down drops the tables and columns.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddConsignmentSendBacksMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261201082848_AddReturnLegsAndCrates";
    private const string This = "20261201104823_AddConsignmentSendBacks";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";
    private static readonly string User = G(12), Pen = G(20), PenUnit = G(30), Unit = G(1);
    private static readonly string D1 = G(0xd001), Trf = G(0xe001), TrfLine = G(0xf001), S1 = G(0xa001), S2 = G(0xa002), C1 = G(0xb001), CL1 = G(0xb101), SB1 = G(0xc001);

    private async Task<TestDatabase> SeededAtPreviousAsync()
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, Previous);
        await ExecuteAsync(database, $"""
            INSERT INTO "StockLocations" ("Id", "CompanyId", "BranchId", "LocationType", "Code", "Name", "IsActive", "CreatedAt")
            VALUES ('{D1}', '{DefaultCompany}', NULL, 'CompanyWarehouse', 'DST-1', 'DST-1', true, now());
            INSERT INTO "StockTransfers" ("CompanyId", "Id", "TransferNo", "BranchId", "SourceLocationId", "DestinationLocationId", "TransitLocationId", "Status", "CreatedAt", "CreatedByUserId")
            VALUES ('{DefaultCompany}', '{Trf}', 'TRF-9001', '{DefaultBranch}', '{DefaultStore}', '{D1}', '{DefaultTransit}', 'Draft', now(), '{User}');
            INSERT INTO "StockTransferLines" ("CompanyId", "Id", "TransferId", "LineNo", "ProductId", "ProductUnitId", "UnitId", "UnitCode", "ConversionFactorToBase", "RequestedQty", "RequestedBaseQty",
                "DispatchedBaseQty", "ReceivedBaseQty", "DamagedBaseQty", "WrittenOffBaseQty", "ReturnedBaseQty")
            VALUES ('{DefaultCompany}', '{TrfLine}', '{Trf}', 1, '{Pen}', '{PenUnit}', '{Unit}', 'pc', 1, 10, 10, 0, 0, 0, 0, 0);
            INSERT INTO "Shipments" ("CompanyId", "Id", "ShipmentNo", "BranchId", "SourceLocationId", "Status", "TransportMode", "TransportVia", "ProviderName", "CreatedAt", "CreatedByUserId")
            VALUES ('{DefaultCompany}', '{S1}', 'SHP-0001', '{DefaultBranch}', '{DefaultStore}', 'Draft', 'Road', 'ExternalProvider', 'Carrier', now(), '{User}'),
                   ('{DefaultCompany}', '{S2}', 'SHP-0002', '{DefaultBranch}', '{D1}', 'Draft', 'Road', 'ExternalProvider', 'Carrier', now(), '{User}');
            INSERT INTO "Consignments" ("CompanyId", "Id", "ShipmentId", "ConsignmentNo", "DestinationLocationId", "Status", "CreatedAt", "CreatedByUserId")
            VALUES ('{DefaultCompany}', '{C1}', '{S1}', 'CON-0001', '{D1}', 'Planned', now(), '{User}');
            INSERT INTO "ConsignmentLines" ("CompanyId", "Id", "ConsignmentId", "StockTransferId", "StockTransferLineId", "ProductId", "ProductUnitId", "UnitId", "UnitCode",
                "ConversionFactorToBase", "EnteredQty", "AllocatedBaseQty", "LoadedBaseQty", "Status", "CreatedAt")
            VALUES ('{DefaultCompany}', '{CL1}', '{C1}', '{Trf}', '{TrfLine}', '{Pen}', '{PenUnit}', '{Unit}', 'pc', 1, 10, 10, 0, 'Active', now());
            """);
        return database;
    }

    private static string SendBackSql(string status = "Planned", string dispatched = "NULL", string received = "NULL, NULL") => $"""
        INSERT INTO "ConsignmentSendBacks" ("CompanyId", "Id", "ConsignmentId", "ReturnShipmentId", "Sequence", "Status", "CreatedAt", "CreatedByUserId", "DispatchedAt", "ReceivedAt", "ReceivedByUserId")
        VALUES ('{DefaultCompany}', '{SB1}', '{C1}', '{S2}', 1, '{status}', now(), '{User}', {dispatched}, {received});
        """;

    private static string LineSql(string bucket, string qty = "2", string received = "NULL") => $"""
        INSERT INTO "ConsignmentSendBackLines" ("CompanyId", "Id", "SendBackId", "ConsignmentLineId", "Bucket", "EnteredQty", "BaseQty", "ReceivedBaseQty")
        VALUES ('{DefaultCompany}', gen_random_uuid(), '{SB1}', '{CL1}', '{bucket}', {qty}, {qty}, {received});
        """;

    [Fact]
    public async Task Up_EarmarksStayWithinTheOpenBucket_AndSendBacksAreConsistent()
    {
        await using var database = await SeededAtPreviousAsync();
        await MigrateToAsync(database, This);
        Assert.Equal(0m, await ScalarAsync<decimal>(database, $"""SELECT "SendBackPendingDamagedBaseQty" + "SendBackPendingRejectedBaseQty" FROM "ConsignmentLines" WHERE "Id" = '{CL1}'"""));

        // 3 damaged, 1 already dispositioned: at most 2 can be earmarked.
        await ExecuteAsync(database, $"""UPDATE "ConsignmentLines" SET "DispatchedBaseQty" = 10, "DamagedBaseQty" = 3, "DispositionedDamagedBaseQty" = 1 WHERE "Id" = '{CL1}'""");
        await ExecuteAsync(database, $"""UPDATE "ConsignmentLines" SET "SendBackPendingDamagedBaseQty" = 2 WHERE "Id" = '{CL1}'""");
        await AssertRaisesAsync(() => ExecuteAsync(database, $"""UPDATE "ConsignmentLines" SET "SendBackPendingDamagedBaseQty" = 3 WHERE "Id" = '{CL1}'"""), "CK_ConsignmentLines_SendBackPending_Valid");
        await AssertRaisesAsync(() => ExecuteAsync(database, $"""UPDATE "ConsignmentLines" SET "SendBackPendingRejectedBaseQty" = 1 WHERE "Id" = '{CL1}'"""), "CK_ConsignmentLines_SendBackPending_Valid");

        await AssertRaisesAsync(() => ExecuteAsync(database, SendBackSql("InTransit")), "CK_ConsignmentSendBacks_Dispatched");
        await AssertRaisesAsync(() => ExecuteAsync(database, SendBackSql("Received", "now()")), "CK_ConsignmentSendBacks_Received");
        await ExecuteAsync(database, SendBackSql());
        await AssertRaisesAsync(() => ExecuteAsync(database, LineSql("Missing")), "CK_ConsignmentSendBackLines_Bucket_Valid");
        await AssertRaisesAsync(() => ExecuteAsync(database, LineSql("Damaged", "0")), "CK_ConsignmentSendBackLines_Qty_Valid");
        await AssertRaisesAsync(() => ExecuteAsync(database, LineSql("Damaged", "2", "3")), "CK_ConsignmentSendBackLines_Qty_Valid");
        await ExecuteAsync(database, LineSql("Damaged"));
        await AssertRaisesAsync(() => ExecuteAsync(database, LineSql("Damaged")), "IX_ConsignmentSendBackLines_SendBack_Line_Bucket");
    }

    [Fact]
    public async Task Down_DropsTheTablesAndColumns()
    {
        await using var database = await SeededAtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, SendBackSql() + LineSql("Rejected", "1"));
        await MigrateToAsync(database, Previous);
        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'ConsignmentLines' AND column_name LIKE 'SendBackPending%'
            """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.tables WHERE table_name IN ('ConsignmentSendBacks', 'ConsignmentSendBackLines')"""));
    }
}

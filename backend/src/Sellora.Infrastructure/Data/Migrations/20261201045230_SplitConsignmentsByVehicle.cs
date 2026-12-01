using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class SplitConsignmentsByVehicle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Consignments_Shipment_Destination_Unassigned_Active",
                table: "Consignments",
                columns: new[] { "ShipmentId", "DestinationLocationId" },
                unique: true,
                filter: "\"Status\" <> 'Cancelled' AND \"ShipmentVehicleId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Consignments_Shipment_Destination_Vehicle_Active",
                table: "Consignments",
                columns: new[] { "ShipmentId", "DestinationLocationId", "ShipmentVehicleId" },
                unique: true,
                filter: "\"Status\" <> 'Cancelled' AND \"ShipmentVehicleId\" IS NOT NULL");

            // FI-D56: the new pair is looser than the old index (existing rows already satisfy it), so they are created first and the old one dropped last.
            migrationBuilder.DropIndex(
                name: "IX_Consignments_ShipmentId_Destination_Active",
                table: "Consignments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old rule allows one live consignment per destination: refuse to go back while a destination is split across vehicles.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "Consignments" WHERE "Status" <> 'Cancelled'
                        GROUP BY "ShipmentId", "DestinationLocationId" HAVING COUNT(*) > 1) THEN
                        RAISE EXCEPTION 'SplitConsignmentsByVehicle: a shipment has a destination split across vehicles; merge or cancel those consignments before rolling back';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Consignments_Shipment_Destination_Unassigned_Active",
                table: "Consignments");

            migrationBuilder.DropIndex(
                name: "IX_Consignments_Shipment_Destination_Vehicle_Active",
                table: "Consignments");

            migrationBuilder.CreateIndex(
                name: "IX_Consignments_ShipmentId_Destination_Active",
                table: "Consignments",
                columns: new[] { "ShipmentId", "DestinationLocationId" },
                unique: true,
                filter: "\"Status\" <> 'Cancelled'");
        }
    }
}

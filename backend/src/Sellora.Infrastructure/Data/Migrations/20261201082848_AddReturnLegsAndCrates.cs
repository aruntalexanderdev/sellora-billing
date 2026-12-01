using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReturnLegsAndCrates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ReturnOfShipmentVehicleId",
                table: "Shipments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CratesBack",
                table: "Consignments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CratesOut",
                table: "Consignments",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Shipments_CompanyId_ReturnOfShipmentVehicleId",
                table: "Shipments",
                columns: new[] { "CompanyId", "ReturnOfShipmentVehicleId" });

            migrationBuilder.CreateIndex(
                name: "IX_Shipments_ReturnOfShipmentVehicleId_Live",
                table: "Shipments",
                column: "ReturnOfShipmentVehicleId",
                unique: true,
                filter: "\"ReturnOfShipmentVehicleId\" IS NOT NULL AND \"Status\" <> 'Cancelled'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Consignments_Crates_NonNegative",
                table: "Consignments",
                sql: "(\"CratesOut\" IS NULL OR \"CratesOut\" >= 0) AND (\"CratesBack\" IS NULL OR \"CratesBack\" >= 0)");

            migrationBuilder.AddForeignKey(
                name: "FK_Shipments_ShipmentVehicles_ReturnOf",
                table: "Shipments",
                columns: new[] { "CompanyId", "ReturnOfShipmentVehicleId" },
                principalTable: "ShipmentVehicles",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Shipments_ShipmentVehicles_ReturnOf",
                table: "Shipments");

            migrationBuilder.DropIndex(
                name: "IX_Shipments_CompanyId_ReturnOfShipmentVehicleId",
                table: "Shipments");

            migrationBuilder.DropIndex(
                name: "IX_Shipments_ReturnOfShipmentVehicleId_Live",
                table: "Shipments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Consignments_Crates_NonNegative",
                table: "Consignments");

            migrationBuilder.DropColumn(
                name: "ReturnOfShipmentVehicleId",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "CratesBack",
                table: "Consignments");

            migrationBuilder.DropColumn(
                name: "CratesOut",
                table: "Consignments");
        }
    }
}

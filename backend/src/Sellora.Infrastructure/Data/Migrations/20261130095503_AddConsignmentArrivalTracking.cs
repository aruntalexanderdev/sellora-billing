using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddConsignmentArrivalTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SealNumber",
                table: "ShipmentVehicles",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArrivedAt",
                table: "Consignments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ArrivedByUserId",
                table: "Consignments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpectedArrivalAt",
                table: "Consignments",
                type: "timestamp with time zone",
                nullable: true);

            // FI-D53 backfill: a consignment that already has a receipt has arrived; its first receipt is the arrival (time and person).
            migrationBuilder.Sql("""
                UPDATE "Consignments" c
                SET "ArrivedAt" = r."VerifiedAt", "ArrivedByUserId" = r."VerifiedByUserId"
                FROM (
                    SELECT DISTINCT ON ("ConsignmentId") "ConsignmentId", "VerifiedAt", "VerifiedByUserId"
                    FROM "ConsignmentReceipts"
                    ORDER BY "ConsignmentId", "VerifiedAt", "Sequence"
                ) r
                WHERE c."Id" = r."ConsignmentId" AND c."ArrivedAt" IS NULL AND c."DispatchedAt" IS NOT NULL;
                """);
            // Validation: every dispatched consignment with a receipt now has an arrival; stop the migration otherwise.
            migrationBuilder.Sql("""
                DO $$
                DECLARE missing bigint;
                BEGIN
                    SELECT COUNT(*) INTO missing FROM "Consignments" c
                    WHERE c."ArrivedAt" IS NULL AND c."DispatchedAt" IS NOT NULL
                      AND EXISTS (SELECT 1 FROM "ConsignmentReceipts" r WHERE r."ConsignmentId" = c."Id");
                    IF missing > 0 THEN
                        RAISE EXCEPTION 'AddConsignmentArrivalTracking: % received consignment(s) without an arrival after backfill', missing;
                    END IF;
                END $$;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Consignments_ArrivedByUserId",
                table: "Consignments",
                column: "ArrivedByUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Consignments_Arrived_Valid",
                table: "Consignments",
                sql: "(\"ArrivedAt\" IS NULL OR \"DispatchedAt\" IS NOT NULL) AND (\"ArrivedAt\" IS NULL) = (\"ArrivedByUserId\" IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_Consignments_Users_ArrivedBy",
                table: "Consignments",
                column: "ArrivedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Consignments_Users_ArrivedBy",
                table: "Consignments");

            migrationBuilder.DropIndex(
                name: "IX_Consignments_ArrivedByUserId",
                table: "Consignments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Consignments_Arrived_Valid",
                table: "Consignments");

            migrationBuilder.DropColumn(
                name: "SealNumber",
                table: "ShipmentVehicles");

            migrationBuilder.DropColumn(
                name: "ArrivedAt",
                table: "Consignments");

            migrationBuilder.DropColumn(
                name: "ArrivedByUserId",
                table: "Consignments");

            migrationBuilder.DropColumn(
                name: "ExpectedArrivalAt",
                table: "Consignments");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddConsignmentSendBacks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "SendBackPendingDamagedBaseQty",
                table: "ConsignmentLines",
                type: "numeric(18,3)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "SendBackPendingRejectedBaseQty",
                table: "ConsignmentLines",
                type: "numeric(18,3)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "ConsignmentSendBacks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConsignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReturnShipmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DispatchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReceivedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DispositionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConsignmentSendBacks", x => x.Id);
                    table.UniqueConstraint("AK_ConsignmentSendBacks_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_ConsignmentSendBacks_Cancelled", "(\"Status\" = 'Cancelled') = (\"CancelledAt\" IS NOT NULL) AND (\"CancelledAt\" IS NULL) = (\"CancelledByUserId\" IS NULL)");
                    table.CheckConstraint("CK_ConsignmentSendBacks_Dispatched", "(\"Status\" IN ('InTransit', 'Received')) = (\"DispatchedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_ConsignmentSendBacks_Received", "(\"Status\" = 'Received') = (\"ReceivedAt\" IS NOT NULL) AND (\"ReceivedAt\" IS NULL) = (\"ReceivedByUserId\" IS NULL)");
                    table.CheckConstraint("CK_ConsignmentSendBacks_Sequence_Positive", "\"Sequence\" > 0");
                    table.CheckConstraint("CK_ConsignmentSendBacks_Status_Valid", "\"Status\" IN ('Planned', 'InTransit', 'Received', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Consignments",
                        columns: x => new { x.CompanyId, x.ConsignmentId },
                        principalTable: "Consignments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Dispositions",
                        columns: x => new { x.CompanyId, x.DispositionId },
                        principalTable: "ConsignmentDispositions",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Shipments_Return",
                        columns: x => new { x.CompanyId, x.ReturnShipmentId },
                        principalTable: "Shipments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Users_CancelledBy",
                        column: x => x.CancelledByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Users_CreatedBy",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBacks_Users_ReceivedBy",
                        column: x => x.ReceivedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ConsignmentSendBackLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SendBackId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConsignmentLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Bucket = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EnteredQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false),
                    BaseQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false),
                    ReceivedBaseQty = table.Column<decimal>(type: "numeric(18,3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConsignmentSendBackLines", x => x.Id);
                    table.UniqueConstraint("AK_ConsignmentSendBackLines_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_ConsignmentSendBackLines_Bucket_Valid", "\"Bucket\" IN ('Damaged', 'Rejected')");
                    table.CheckConstraint("CK_ConsignmentSendBackLines_Qty_Valid", "\"BaseQty\" > 0 AND \"EnteredQty\" > 0 AND (\"ReceivedBaseQty\" IS NULL OR (\"ReceivedBaseQty\" >= 0 AND \"ReceivedBaseQty\" <= \"BaseQty\"))");
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBackLines_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBackLines_ConsignmentLines",
                        columns: x => new { x.CompanyId, x.ConsignmentLineId },
                        principalTable: "ConsignmentLines",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConsignmentSendBackLines_SendBacks",
                        columns: x => new { x.CompanyId, x.SendBackId },
                        principalTable: "ConsignmentSendBacks",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ConsignmentLines_SendBackPending_Valid",
                table: "ConsignmentLines",
                sql: "\"SendBackPendingDamagedBaseQty\" >= 0 AND \"SendBackPendingRejectedBaseQty\" >= 0 AND \"DispositionedDamagedBaseQty\" + \"SendBackPendingDamagedBaseQty\" <= \"DamagedBaseQty\" AND \"DispositionedRejectedBaseQty\" + \"SendBackPendingRejectedBaseQty\" <= \"RejectedBaseQty\"");

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBackLines_CompanyId_ConsignmentLineId",
                table: "ConsignmentSendBackLines",
                columns: new[] { "CompanyId", "ConsignmentLineId" });

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBackLines_CompanyId_SendBackId",
                table: "ConsignmentSendBackLines",
                columns: new[] { "CompanyId", "SendBackId" });

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBackLines_SendBack_Line_Bucket",
                table: "ConsignmentSendBackLines",
                columns: new[] { "SendBackId", "ConsignmentLineId", "Bucket" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_CancelledByUserId",
                table: "ConsignmentSendBacks",
                column: "CancelledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_CompanyId_ConsignmentId",
                table: "ConsignmentSendBacks",
                columns: new[] { "CompanyId", "ConsignmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_CompanyId_DispositionId",
                table: "ConsignmentSendBacks",
                columns: new[] { "CompanyId", "DispositionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_CompanyId_ReturnShipmentId",
                table: "ConsignmentSendBacks",
                columns: new[] { "CompanyId", "ReturnShipmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_CompanyId_Status",
                table: "ConsignmentSendBacks",
                columns: new[] { "CompanyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_ConsignmentId_Sequence",
                table: "ConsignmentSendBacks",
                columns: new[] { "ConsignmentId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_CreatedByUserId",
                table: "ConsignmentSendBacks",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ConsignmentSendBacks_ReceivedByUserId",
                table: "ConsignmentSendBacks",
                column: "ReceivedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConsignmentSendBackLines");

            migrationBuilder.DropTable(
                name: "ConsignmentSendBacks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ConsignmentLines_SendBackPending_Valid",
                table: "ConsignmentLines");

            migrationBuilder.DropColumn(
                name: "SendBackPendingDamagedBaseQty",
                table: "ConsignmentLines");

            migrationBuilder.DropColumn(
                name: "SendBackPendingRejectedBaseQty",
                table: "ConsignmentLines");
        }
    }
}

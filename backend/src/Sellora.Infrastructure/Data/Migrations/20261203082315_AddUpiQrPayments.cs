using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUpiQrPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Provider",
                table: "SalesPayments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "SalesPayments",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpiPayeeName",
                table: "SalesPayments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpiVpa",
                table: "SalesPayments",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpiPayeeName",
                table: "FinancialAccounts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpiVpa",
                table: "FinancialAccounts",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PaymentReferenceClaims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentMethod = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    SalesPaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleasedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleasedBySalesPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentReferenceClaims", x => x.Id);
                    table.CheckConstraint("CK_PaymentReferenceClaims_Released", "(\"ReleasedAt\" IS NULL) = (\"ReleasedBySalesPaymentId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_PaymentReferenceClaims_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentReferenceClaims_SalesPayments_ReleasedBySalesPayment~",
                        column: x => x.ReleasedBySalesPaymentId,
                        principalTable: "SalesPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentReferenceClaims_SalesPayments_SalesPaymentId",
                        column: x => x.SalesPaymentId,
                        principalTable: "SalesPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UpiPaymentAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    PayeeVpa = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    PayeeName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedSalesPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpiPaymentAttempts", x => x.Id);
                    table.CheckConstraint("CK_UpiPaymentAttempts_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_UpiPaymentAttempts_Closed", "(\"Status\" IN ('Cancelled', 'Expired')) = (\"ClosedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_UpiPaymentAttempts_Confirmed", "(\"Status\" = 'Confirmed') = (\"ConfirmedSalesPaymentId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_FinancialAccounts_CompanyId_AccountId",
                        columns: x => new { x.CompanyId, x.AccountId },
                        principalTable: "FinancialAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_SalesPayments_ConfirmedSalesPaymentId",
                        column: x => x.ConfirmedSalesPaymentId,
                        principalTable: "SalesPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_Users_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_Users_ConfirmedByUserId",
                        column: x => x.ConfirmedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UpiPaymentAttempts_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesPayments_Reference",
                table: "SalesPayments",
                column: "Reference");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_UpiSnapshot",
                table: "SalesPayments",
                sql: "(\"UpiVpa\" IS NULL) = (\"UpiPayeeName\" IS NULL) AND (\"UpiVpa\" IS NULL OR \"PaymentMethod\" = 'Upi')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_UpiUtr",
                table: "SalesPayments",
                sql: "\"PaymentMethod\" <> 'Upi' OR \"Kind\" <> 'Payment' OR \"Reference\" IS NULL OR \"Reference\" ~ '^[0-9]{12}$'");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialAccounts_CompanyId_UpiVpa",
                table: "FinancialAccounts",
                columns: new[] { "CompanyId", "UpiVpa" },
                unique: true,
                filter: "\"UpiVpa\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FinancialAccounts_Upi",
                table: "FinancialAccounts",
                sql: "(\"UpiVpa\" IS NULL) = (\"UpiPayeeName\" IS NULL) AND (\"UpiVpa\" IS NULL OR \"Kind\" = 'Bank')");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReferenceClaims_Active",
                table: "PaymentReferenceClaims",
                columns: new[] { "CompanyId", "PaymentMethod", "Reference" },
                unique: true,
                filter: "\"ReleasedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReferenceClaims_ReleasedBySalesPaymentId",
                table: "PaymentReferenceClaims",
                column: "ReleasedBySalesPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReferenceClaims_SalesPaymentId",
                table: "PaymentReferenceClaims",
                column: "SalesPaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_ClosedByUserId",
                table: "UpiPaymentAttempts",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_CompanyId_AccountId",
                table: "UpiPaymentAttempts",
                columns: new[] { "CompanyId", "AccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_CompanyId_SalesInvoiceId_CreatedAt",
                table: "UpiPaymentAttempts",
                columns: new[] { "CompanyId", "SalesInvoiceId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_ConfirmedByUserId",
                table: "UpiPaymentAttempts",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_ConfirmedSalesPaymentId",
                table: "UpiPaymentAttempts",
                column: "ConfirmedSalesPaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_CreatedByUserId",
                table: "UpiPaymentAttempts",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_SalesInvoiceId_Pending",
                table: "UpiPaymentAttempts",
                column: "SalesInvoiceId",
                unique: true,
                filter: "\"Status\" = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentReferenceClaims");

            migrationBuilder.DropTable(
                name: "UpiPaymentAttempts");

            migrationBuilder.DropIndex(
                name: "IX_SalesPayments_Reference",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_UpiSnapshot",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_UpiUtr",
                table: "SalesPayments");

            migrationBuilder.DropIndex(
                name: "IX_FinancialAccounts_CompanyId_UpiVpa",
                table: "FinancialAccounts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FinancialAccounts_Upi",
                table: "FinancialAccounts");

            migrationBuilder.DropColumn(
                name: "Provider",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "UpiPayeeName",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "UpiVpa",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "UpiPayeeName",
                table: "FinancialAccounts");

            migrationBuilder.DropColumn(
                name: "UpiVpa",
                table: "FinancialAccounts");
        }
    }
}

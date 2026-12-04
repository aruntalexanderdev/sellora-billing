using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPrintDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CustomerAddress",
                table: "SalesInvoices",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerGstin",
                table: "SalesInvoices",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerName",
                table: "SalesInvoices",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerPhone",
                table: "SalesInvoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerStateName",
                table: "SalesInvoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductName",
                table: "SalesInvoiceLines",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Gstin",
                table: "Customers",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GstRegistrationType",
                table: "BusinessSettings",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Regular");

            // PD-D27/PD-D29: backfill the snapshot columns of existing sales rows from the current masters (frozen SQL, idempotent).
            migrationBuilder.Sql(MigrationSql.Read("20261204030606_AddPrintDocuments.backfill.sql"));

            migrationBuilder.CreateTable(
                name: "PrintLogos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    SizeBytes = table.Column<int>(type: "integer", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UploadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UploadedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrintLogos", x => x.Id);
                    table.CheckConstraint("CK_PrintLogos_ContentType_Valid", "\"ContentType\" IN ('image/png', 'image/jpeg')");
                    table.CheckConstraint("CK_PrintLogos_SizeBytes_Range", "\"SizeBytes\" BETWEEN 1 AND 524288");
                    table.ForeignKey(
                        name: "FK_PrintLogos_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintLogos_Users_UploadedByUserId",
                        column: x => x.UploadedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PrintLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    DocumentType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentNumber = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Format = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                    Output = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CopyNo = table.Column<int>(type: "integer", nullable: false),
                    Copies = table.Column<short>(type: "smallint", nullable: false),
                    PrintedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PrintedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrintLogs", x => x.Id);
                    table.CheckConstraint("CK_PrintLogs_Copies_Positive", "\"Copies\" >= 1");
                    table.CheckConstraint("CK_PrintLogs_CopyNo_Positive", "\"CopyNo\" >= 1");
                    table.CheckConstraint("CK_PrintLogs_DocumentType_Valid", "\"DocumentType\" IN ('SalesInvoice', 'SalesReturn', 'Purchase', 'PurchaseReturn', 'StockTransfer', 'Shipment', 'Consignment', 'SendBack', 'StockAdjustment', 'Expense', 'ReceiptVoucher', 'PaymentVoucher')");
                    table.CheckConstraint("CK_PrintLogs_Format_Valid", "\"Format\" IN ('T80', 'T112', 'A4', 'A5', 'A4Portrait', 'A4Landscape')");
                    table.CheckConstraint("CK_PrintLogs_Output_Valid", "\"Output\" IN ('Browser', 'Pdf')");
                    table.ForeignKey(
                        name: "FK_PrintLogs_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintLogs_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintLogs_Users_PrintedByUserId",
                        column: x => x.PrintedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PrintSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    HeaderLines = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FooterText = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    TermsText = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SignatureLabel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BankAccountName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BankAccountNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    BankIfsc = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    BankBranchName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UpiFinancialAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LogoId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShowLogo = table.Column<bool>(type: "boolean", nullable: true),
                    ShowBankDetails = table.Column<bool>(type: "boolean", nullable: true),
                    ShowUpiQr = table.Column<bool>(type: "boolean", nullable: true),
                    ShowHsn = table.Column<bool>(type: "boolean", nullable: true),
                    ShowDiscount = table.Column<bool>(type: "boolean", nullable: true),
                    ShowYouSaved = table.Column<bool>(type: "boolean", nullable: true),
                    ShowSignature = table.Column<bool>(type: "boolean", nullable: true),
                    ShowTerms = table.Column<bool>(type: "boolean", nullable: true),
                    ChallanShowValue = table.Column<bool>(type: "boolean", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrintSettings", x => x.Id);
                    table.CheckConstraint("CK_PrintSettings_Id_NotEmpty", "\"Id\" <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_PrintSettings_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintSettings_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintSettings_FinancialAccounts_CompanyId_UpiFinancialAccountId",
                        columns: x => new { x.CompanyId, x.UpiFinancialAccountId },
                        principalTable: "FinancialAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintSettings_PrintLogos_LogoId",
                        column: x => x.LogoId,
                        principalTable: "PrintLogos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PrintSettings_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PrintDocumentTypeSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PrintSettingsId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DefaultFormat = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: true),
                    Copies = table.Column<short>(type: "smallint", nullable: true),
                    CopyLabelsEnabled = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrintDocumentTypeSettings", x => x.Id);
                    table.CheckConstraint("CK_PrintDocumentTypeSettings_Copies_Range", "\"Copies\" IS NULL OR \"Copies\" BETWEEN 1 AND 3");
                    table.CheckConstraint("CK_PrintDocumentTypeSettings_DefaultFormat_Valid", "\"DefaultFormat\" IS NULL OR \"DefaultFormat\" IN ('T80', 'T112', 'A4', 'A5', 'A4Portrait', 'A4Landscape')");
                    table.CheckConstraint("CK_PrintDocumentTypeSettings_DocumentType_Valid", "\"DocumentType\" IN ('SalesInvoice', 'SalesReturn', 'Purchase', 'PurchaseReturn', 'StockTransfer', 'Shipment', 'Consignment', 'SendBack', 'StockAdjustment', 'Expense', 'ReceiptVoucher', 'PaymentVoucher')");
                    table.ForeignKey(
                        name: "FK_PrintDocumentTypeSettings_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PrintDocumentTypeSettings_PrintSettings_PrintSettingsId",
                        column: x => x.PrintSettingsId,
                        principalTable: "PrintSettings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_BusinessSettings_GstRegistrationType_Valid",
                table: "BusinessSettings",
                sql: "\"GstRegistrationType\" IN ('Regular', 'Composition')");

            migrationBuilder.CreateIndex(
                name: "IX_PrintDocumentTypeSettings_CompanyId",
                table: "PrintDocumentTypeSettings",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_PrintDocumentTypeSettings_PrintSettingsId_DocumentType",
                table: "PrintDocumentTypeSettings",
                columns: new[] { "PrintSettingsId", "DocumentType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PrintLogos_CompanyId",
                table: "PrintLogos",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_PrintLogos_UploadedByUserId",
                table: "PrintLogos",
                column: "UploadedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PrintLogs_CompanyId_BranchId",
                table: "PrintLogs",
                columns: new[] { "CompanyId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_PrintLogs_CompanyId_DocumentType_DocumentId_CopyNo",
                table: "PrintLogs",
                columns: new[] { "CompanyId", "DocumentType", "DocumentId", "CopyNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PrintLogs_CompanyId_PrintedAt",
                table: "PrintLogs",
                columns: new[] { "CompanyId", "PrintedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PrintLogs_PrintedByUserId",
                table: "PrintLogs",
                column: "PrintedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PrintSettings_CompanyId",
                table: "PrintSettings",
                column: "CompanyId",
                unique: true,
                filter: "\"BranchId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PrintSettings_CompanyId_BranchId",
                table: "PrintSettings",
                columns: new[] { "CompanyId", "BranchId" },
                unique: true,
                filter: "\"BranchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PrintSettings_CompanyId_UpiFinancialAccountId",
                table: "PrintSettings",
                columns: new[] { "CompanyId", "UpiFinancialAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_PrintSettings_LogoId",
                table: "PrintSettings",
                column: "LogoId");

            migrationBuilder.CreateIndex(
                name: "IX_PrintSettings_UpdatedByUserId",
                table: "PrintSettings",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PrintDocumentTypeSettings");

            migrationBuilder.DropTable(
                name: "PrintLogs");

            migrationBuilder.DropTable(
                name: "PrintSettings");

            migrationBuilder.DropTable(
                name: "PrintLogos");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BusinessSettings_GstRegistrationType_Valid",
                table: "BusinessSettings");

            migrationBuilder.DropColumn(
                name: "CustomerAddress",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "CustomerGstin",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "CustomerName",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "CustomerPhone",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "CustomerStateName",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "ProductName",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "Gstin",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "GstRegistrationType",
                table: "BusinessSettings");
        }
    }
}

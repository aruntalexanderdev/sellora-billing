using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMrp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Mrp",
                table: "SalesReturnLines",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AboveMrp",
                table: "SalesInvoiceLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AboveMrpReason",
                table: "SalesInvoiceLines",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Mrp",
                table: "SalesInvoiceLines",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MrpCheckUnitPrice",
                table: "SalesInvoiceLines",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceSource",
                table: "SalesInvoiceLines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Mrp",
                table: "PurchaseOrderLines",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Mrp",
                table: "PurchaseBatches",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MrpUnitFactor",
                table: "PurchaseBatches",
                type: "numeric(18,6)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Mrp",
                table: "ProductUnits",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowMrp",
                table: "PrintSettings",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BlockSalesAboveMrp",
                table: "BusinessSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesReturnLines_Mrp_Positive",
                table: "SalesReturnLines",
                sql: "\"Mrp\" IS NULL OR \"Mrp\" > 0");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceLines_AboveMrp",
                table: "SalesInvoiceLines",
                column: "SalesInvoiceId",
                filter: "\"AboveMrp\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_AboveMrp_NeedsMrpAndReason",
                table: "SalesInvoiceLines",
                sql: "NOT \"AboveMrp\" OR (\"Mrp\" IS NOT NULL AND \"AboveMrpReason\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_AboveMrpReason_NeedsFlag",
                table: "SalesInvoiceLines",
                sql: "\"AboveMrpReason\" IS NULL OR \"AboveMrp\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_Mrp_Positive",
                table: "SalesInvoiceLines",
                sql: "\"Mrp\" IS NULL OR \"Mrp\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_MrpCheckUnitPrice_HasMrp",
                table: "SalesInvoiceLines",
                sql: "\"MrpCheckUnitPrice\" IS NULL OR \"Mrp\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceSource_Valid",
                table: "SalesInvoiceLines",
                sql: "\"PriceSource\" IS NULL OR \"PriceSource\" IN ('List', 'Mrp', 'Manual')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseOrderLines_Mrp_Positive",
                table: "PurchaseOrderLines",
                sql: "\"Mrp\" IS NULL OR \"Mrp\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseBatches_Mrp_BothOrNeither",
                table: "PurchaseBatches",
                sql: "(\"Mrp\" IS NULL) = (\"MrpUnitFactor\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseBatches_Mrp_Positive",
                table: "PurchaseBatches",
                sql: "\"Mrp\" IS NULL OR \"Mrp\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseBatches_MrpUnitFactor_Positive",
                table: "PurchaseBatches",
                sql: "\"MrpUnitFactor\" IS NULL OR \"MrpUnitFactor\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProductUnits_Mrp_Positive",
                table: "ProductUnits",
                sql: "\"Mrp\" IS NULL OR \"Mrp\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesReturnLines_Mrp_Positive",
                table: "SalesReturnLines");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoiceLines_AboveMrp",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_AboveMrp_NeedsMrpAndReason",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_AboveMrpReason_NeedsFlag",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_Mrp_Positive",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_MrpCheckUnitPrice_HasMrp",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceSource_Valid",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseOrderLines_Mrp_Positive",
                table: "PurchaseOrderLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseBatches_Mrp_BothOrNeither",
                table: "PurchaseBatches");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseBatches_Mrp_Positive",
                table: "PurchaseBatches");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseBatches_MrpUnitFactor_Positive",
                table: "PurchaseBatches");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProductUnits_Mrp_Positive",
                table: "ProductUnits");

            migrationBuilder.DropColumn(
                name: "Mrp",
                table: "SalesReturnLines");

            migrationBuilder.DropColumn(
                name: "AboveMrp",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "AboveMrpReason",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "Mrp",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "MrpCheckUnitPrice",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "PriceSource",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "Mrp",
                table: "PurchaseOrderLines");

            migrationBuilder.DropColumn(
                name: "Mrp",
                table: "PurchaseBatches");

            migrationBuilder.DropColumn(
                name: "MrpUnitFactor",
                table: "PurchaseBatches");

            migrationBuilder.DropColumn(
                name: "Mrp",
                table: "ProductUnits");

            migrationBuilder.DropColumn(
                name: "ShowMrp",
                table: "PrintSettings");

            migrationBuilder.DropColumn(
                name: "BlockSalesAboveMrp",
                table: "BusinessSettings");
        }
    }
}

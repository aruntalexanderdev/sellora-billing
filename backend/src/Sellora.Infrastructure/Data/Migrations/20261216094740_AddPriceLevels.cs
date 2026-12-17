using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPriceLevels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Pre-check (spec "Pre-check"): there was no unique index on open prices, so two open rows for one unit would break
            // UX_SellingPrices_Open_Company; a negative price would break CK_SellingPrices_Price_NonNegative. Resolve them, then re-run.
            migrationBuilder.Sql("""
                DO $g$
                DECLARE dup_units text; neg_rows bigint;
                BEGIN
                    SELECT string_agg(u::text, ', ') INTO dup_units FROM (SELECT "ProductUnitId" AS u FROM "SellingPrices" WHERE "EffectiveTo" IS NULL GROUP BY 1 HAVING COUNT(*) > 1) d;
                    IF dup_units IS NOT NULL THEN
                        RAISE EXCEPTION 'AddPriceLevels: product units with more than one open selling price must be resolved before migrating: [%].', dup_units;
                    END IF;
                    SELECT COUNT(*) INTO neg_rows FROM "SellingPrices" WHERE "Price" < 0;
                    IF neg_rows > 0 THEN
                        RAISE EXCEPTION 'AddPriceLevels: % selling price rows have a negative price; fix them before migrating.', neg_rows;
                    END IF;
                END $g$;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                table: "SellingPrices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceLevel",
                table: "SellingPrices",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Retail");

            migrationBuilder.AddColumn<string>(
                name: "PriceLevel",
                table: "SalesInvoices",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceLevel",
                table: "SalesInvoiceLines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceScope",
                table: "SalesInvoiceLines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowPriceLevel",
                table: "PrintSettings",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DefaultPriceLevel",
                table: "Customers",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Retail");

            migrationBuilder.CreateTable(
                name: "PriceLevels",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    SortOrder = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceLevels", x => new { x.CompanyId, x.Code });
                    table.CheckConstraint("CK_PriceLevels_Code_Valid", "\"Code\" IN ('Retail', 'Wholesale', 'Special')");
                    table.ForeignKey(
                        name: "FK_PriceLevels_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Seed the three level labels for every existing company (new companies: PlatformService and DbSeeder). Idempotent.
            migrationBuilder.Sql("""
                INSERT INTO "PriceLevels" ("CompanyId", "Code", "Name", "SortOrder")
                SELECT c."Id", v.code, v.name, v.sort
                FROM "Companies" c
                CROSS JOIN (VALUES ('Retail', 'Retail', 1), ('Wholesale', 'Wholesale', 2), ('Special', 'Special', 3)) AS v(code, name, sort)
                ON CONFLICT ("CompanyId", "Code") DO NOTHING;
                """);

            migrationBuilder.CreateTable(
                name: "ProductBranchSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReorderLevel = table.Column<decimal>(type: "numeric(18,3)", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductBranchSettings", x => x.Id);
                    table.CheckConstraint("CK_ProductBranchSettings_ReorderLevel_NonNegative", "\"ReorderLevel\" IS NULL OR \"ReorderLevel\" >= 0");
                    table.ForeignKey(
                        name: "FK_ProductBranchSettings_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductBranchSettings_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductBranchSettings_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductBranchSettings_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SellingPrices_BranchId",
                table: "SellingPrices",
                column: "BranchId",
                filter: "\"BranchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_SellingPrices_Open_Branch",
                table: "SellingPrices",
                columns: new[] { "ProductUnitId", "PriceLevel", "BranchId" },
                unique: true,
                filter: "\"EffectiveTo\" IS NULL AND \"BranchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_SellingPrices_Open_Company",
                table: "SellingPrices",
                columns: new[] { "ProductUnitId", "PriceLevel" },
                unique: true,
                filter: "\"EffectiveTo\" IS NULL AND \"BranchId\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SellingPrices_Price_NonNegative",
                table: "SellingPrices",
                sql: "\"Price\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SellingPrices_PriceLevel_Valid",
                table: "SellingPrices",
                sql: "\"PriceLevel\" IN ('Retail', 'Wholesale', 'Special')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoices_PriceLevel_Valid",
                table: "SalesInvoices",
                sql: "\"PriceLevel\" IS NULL OR \"PriceLevel\" IN ('Retail', 'Wholesale', 'Special')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceLevel_PairsScope",
                table: "SalesInvoiceLines",
                sql: "(\"PriceLevel\" IS NULL) = (\"PriceScope\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceLevel_Valid",
                table: "SalesInvoiceLines",
                sql: "\"PriceLevel\" IS NULL OR \"PriceLevel\" IN ('Retail', 'Wholesale', 'Special')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceScope_IsList",
                table: "SalesInvoiceLines",
                sql: "\"PriceScope\" IS NULL OR (\"PriceSource\" = 'List' AND \"ListUnitPrice\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceScope_Valid",
                table: "SalesInvoiceLines",
                sql: "\"PriceScope\" IS NULL OR \"PriceScope\" IN ('Company', 'Branch')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Customers_DefaultPriceLevel_Valid",
                table: "Customers",
                sql: "\"DefaultPriceLevel\" IN ('Retail', 'Wholesale', 'Special')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Customers_WalkIn_Retail",
                table: "Customers",
                sql: "NOT \"IsWalkIn\" OR \"DefaultPriceLevel\" = 'Retail'");

            migrationBuilder.CreateIndex(
                name: "IX_ProductBranchSettings_CompanyId_BranchId",
                table: "ProductBranchSettings",
                columns: new[] { "CompanyId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductBranchSettings_ProductId",
                table: "ProductBranchSettings",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductBranchSettings_UpdatedByUserId",
                table: "ProductBranchSettings",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_ProductBranchSettings_Company_Product_Branch",
                table: "ProductBranchSettings",
                columns: new[] { "CompanyId", "ProductId", "BranchId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SellingPrices_Branches_BranchId",
                table: "SellingPrices",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy: branch prices and non-Retail prices are deleted so that exactly one (company Retail) row per unit remains. The real rollback is the pre-deploy snapshot (D10).
            migrationBuilder.Sql("""DELETE FROM "SellingPrices" WHERE "BranchId" IS NOT NULL OR "PriceLevel" <> 'Retail';""");

            migrationBuilder.DropForeignKey(
                name: "FK_SellingPrices_Branches_BranchId",
                table: "SellingPrices");

            migrationBuilder.DropTable(
                name: "PriceLevels");

            migrationBuilder.DropTable(
                name: "ProductBranchSettings");

            migrationBuilder.DropIndex(
                name: "IX_SellingPrices_BranchId",
                table: "SellingPrices");

            migrationBuilder.DropIndex(
                name: "UX_SellingPrices_Open_Branch",
                table: "SellingPrices");

            migrationBuilder.DropIndex(
                name: "UX_SellingPrices_Open_Company",
                table: "SellingPrices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SellingPrices_Price_NonNegative",
                table: "SellingPrices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SellingPrices_PriceLevel_Valid",
                table: "SellingPrices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoices_PriceLevel_Valid",
                table: "SalesInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceLevel_PairsScope",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceLevel_Valid",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceScope_IsList",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_PriceScope_Valid",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Customers_DefaultPriceLevel_Valid",
                table: "Customers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Customers_WalkIn_Retail",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "SellingPrices");

            migrationBuilder.DropColumn(
                name: "PriceLevel",
                table: "SellingPrices");

            migrationBuilder.DropColumn(
                name: "PriceLevel",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "PriceLevel",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "PriceScope",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "ShowPriceLevel",
                table: "PrintSettings");

            migrationBuilder.DropColumn(
                name: "DefaultPriceLevel",
                table: "Customers");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.CreateTable(
                name: "Offers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    AllBranches = table.Column<bool>(type: "boolean", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Value = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    MaxDiscount = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    MinBillAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    StartsAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Weekdays = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)127),
                    WindowStart = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    WindowEnd = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    AllowBelowCost = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PausedByCompany = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RejectionReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Offers", x => x.Id);
                    table.UniqueConstraint("AK_Offers_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_Offers_BranchOffer_Limits", "\"BranchId\" IS NULL OR (NOT \"AllBranches\" AND NOT \"AllowBelowCost\")");
                    table.CheckConstraint("CK_Offers_CompanyOffer_NoApproval", "\"BranchId\" IS NOT NULL OR \"Status\" NOT IN ('Pending', 'Rejected')");
                    table.CheckConstraint("CK_Offers_Decided_Pair", "(\"DecidedAt\" IS NULL) = (\"DecidedByUserId\" IS NULL)");
                    table.CheckConstraint("CK_Offers_Kind_Valid", "\"Kind\" IN ('LinePercent', 'LineAmount', 'BillPercent', 'BillAmount')");
                    table.CheckConstraint("CK_Offers_MaxDiscount_PercentOnly", "\"MaxDiscount\" IS NULL OR (\"MaxDiscount\" > 0 AND NOT (\"Kind\" IN ('LineAmount', 'BillAmount')))");
                    table.CheckConstraint("CK_Offers_MinBillAmount_BillOnly", "(\"MinBillAmount\" IS NOT NULL) = (\"Kind\" IN ('BillPercent', 'BillAmount')) AND (\"MinBillAmount\" IS NULL OR \"MinBillAmount\" > 0)");
                    table.CheckConstraint("CK_Offers_Name_NotBlank", "btrim(\"Name\") <> ''");
                    table.CheckConstraint("CK_Offers_PausedByCompany_WhenPaused", "NOT \"PausedByCompany\" OR \"Status\" = 'Paused'");
                    table.CheckConstraint("CK_Offers_Period", "\"EndsAt\" > \"StartsAt\"");
                    table.CheckConstraint("CK_Offers_Rejected_HasReason", "\"Status\" <> 'Rejected' OR btrim(COALESCE(\"RejectionReason\", '')) <> ''");
                    table.CheckConstraint("CK_Offers_Status_Valid", "\"Status\" IN ('Draft', 'Pending', 'Approved', 'Rejected', 'Paused', 'Ended')");
                    table.CheckConstraint("CK_Offers_Submitted_Pair", "(\"SubmittedAt\" IS NULL) = (\"SubmittedByUserId\" IS NULL)");
                    table.CheckConstraint("CK_Offers_Value_Range", "\"Value\" > 0 AND (\"Kind\" IN ('LineAmount', 'BillAmount') OR \"Value\" <= 100)");
                    table.CheckConstraint("CK_Offers_Weekdays_Range", "\"Weekdays\" BETWEEN 1 AND 127");
                    table.CheckConstraint("CK_Offers_Window_Pair", "(\"WindowStart\" IS NULL) = (\"WindowEnd\" IS NULL) AND (\"WindowStart\" IS NULL OR \"WindowStart\" <> \"WindowEnd\")");
                    table.ForeignKey(
                        name: "FK_Offers_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Offers_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Offers_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Offers_Users_DecidedByUserId",
                        column: x => x.DecidedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Offers_Users_SubmittedByUserId",
                        column: x => x.SubmittedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Offers_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OfferBranches",
                columns: table => new
                {
                    OfferId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfferBranches", x => new { x.OfferId, x.BranchId });
                    table.ForeignKey(
                        name: "FK_OfferBranches_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OfferBranches_Offers_OfferId",
                        column: x => x.OfferId,
                        principalTable: "Offers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OfferPriceLevels",
                columns: table => new
                {
                    OfferId = table.Column<Guid>(type: "uuid", nullable: false),
                    PriceLevel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfferPriceLevels", x => new { x.OfferId, x.PriceLevel });
                    table.CheckConstraint("CK_OfferPriceLevels_PriceLevel_Valid", "\"PriceLevel\" IN ('Retail', 'Wholesale', 'Special')");
                    table.ForeignKey(
                        name: "FK_OfferPriceLevels_Offers_OfferId",
                        column: x => x.OfferId,
                        principalTable: "Offers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OfferTargets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OfferId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProductUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubcategoryId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfferTargets", x => x.Id);
                    table.CheckConstraint("CK_OfferTargets_Ids_MatchType", "(\"ProductId\" IS NOT NULL) = (\"TargetType\" = 'Product') AND (\"CategoryId\" IS NOT NULL) = (\"TargetType\" = 'Category') AND (\"SubcategoryId\" IS NOT NULL) = (\"TargetType\" = 'Subcategory') AND (\"ProductUnitId\" IS NULL OR \"ProductId\" IS NOT NULL)");
                    table.CheckConstraint("CK_OfferTargets_TargetType_Valid", "\"TargetType\" IN ('Product', 'Category', 'Subcategory')");
                    table.ForeignKey(
                        name: "FK_OfferTargets_Offers_OfferId",
                        column: x => x.OfferId,
                        principalTable: "Offers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OfferTargets_ProductCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "ProductCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OfferTargets_ProductSubcategories_SubcategoryId",
                        column: x => x.SubcategoryId,
                        principalTable: "ProductSubcategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OfferTargets_ProductUnits_ProductId_ProductUnitId",
                        columns: x => new { x.ProductId, x.ProductUnitId },
                        principalTable: "ProductUnits",
                        principalColumns: new[] { "ProductId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OfferTargets_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OfferBranches_BranchId",
                table: "OfferBranches",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Offers_CompanyId_BranchId",
                table: "Offers",
                columns: new[] { "CompanyId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_Offers_CreatedByUserId",
                table: "Offers",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Offers_DecidedByUserId",
                table: "Offers",
                column: "DecidedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Offers_Live",
                table: "Offers",
                columns: new[] { "CompanyId", "EndsAt" },
                filter: "\"Status\" = 'Approved'");

            migrationBuilder.CreateIndex(
                name: "IX_Offers_SubmittedByUserId",
                table: "Offers",
                column: "SubmittedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Offers_UpdatedByUserId",
                table: "Offers",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OfferTargets_CategoryId",
                table: "OfferTargets",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_OfferTargets_ProductId_ProductUnitId",
                table: "OfferTargets",
                columns: new[] { "ProductId", "ProductUnitId" });

            migrationBuilder.CreateIndex(
                name: "IX_OfferTargets_SubcategoryId",
                table: "OfferTargets",
                column: "SubcategoryId");

            migrationBuilder.CreateIndex(
                name: "UX_OfferTargets_Offer_Target",
                table: "OfferTargets",
                columns: new[] { "OfferId", "ProductId", "ProductUnitId", "CategoryId", "SubcategoryId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            // The sales tables come last, so they are locked only for these catalog changes: nullable or constant-default columns (no rewrite), and constraints that are
            // NOT VALID (no scan). ValidateOfferConstraints checks the existing rows and builds the two partial indexes.
            migrationBuilder.AddColumn<decimal>(
                name: "BillOfferAmount",
                table: "SalesInvoices",
                type: "numeric(18,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "BillOfferId",
                table: "SalesInvoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillOfferKind",
                table: "SalesInvoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BillOfferMinAmount",
                table: "SalesInvoices",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillOfferName",
                table: "SalesInvoices",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BillOfferValue",
                table: "SalesInvoices",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BillOfferShare",
                table: "SalesInvoiceLines",
                type: "numeric(18,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "OfferDiscount",
                table: "SalesInvoiceLines",
                type: "numeric(18,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "OfferId",
                table: "SalesInvoiceLines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OfferKind",
                table: "SalesInvoiceLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OfferName",
                table: "SalesInvoiceLines",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OfferValue",
                table: "SalesInvoiceLines",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.Sql("""
                ALTER TABLE "SalesInvoices"
                  ADD CONSTRAINT "CK_SalesInvoices_BillOffer_Snapshot" CHECK (("BillOfferId" IS NULL) = ("BillOfferName" IS NULL) AND ("BillOfferId" IS NULL) = ("BillOfferKind" IS NULL) AND ("BillOfferId" IS NULL) = ("BillOfferValue" IS NULL) AND ("BillOfferId" IS NULL) = ("BillOfferMinAmount" IS NULL) AND ("BillOfferKind" IS NULL OR "BillOfferKind" IN ('BillPercent', 'BillAmount')) AND "BillOfferAmount" >= 0 AND ("BillOfferAmount" = 0 OR "BillOfferId" IS NOT NULL)) NOT VALID,
                  ADD CONSTRAINT "FK_SalesInvoices_Offers_CompanyId_BillOfferId" FOREIGN KEY ("CompanyId", "BillOfferId") REFERENCES "Offers" ("CompanyId", "Id") ON DELETE RESTRICT NOT VALID;
                ALTER TABLE "SalesInvoiceLines"
                  ADD CONSTRAINT "CK_SalesInvoiceLines_OfferAmounts_NonNegative" CHECK ("OfferDiscount" >= 0 AND "BillOfferShare" >= 0) NOT VALID,
                  ADD CONSTRAINT "CK_SalesInvoiceLines_Discounts_WithinGross" CHECK ("Discount" + "OfferDiscount" <= "Qty" * "UnitPrice") NOT VALID,
                  ADD CONSTRAINT "CK_SalesInvoiceLines_Offer_Snapshot" CHECK (("OfferId" IS NULL) = ("OfferName" IS NULL) AND ("OfferId" IS NULL) = ("OfferKind" IS NULL) AND ("OfferId" IS NULL) = ("OfferValue" IS NULL) AND ("OfferKind" IS NULL OR "OfferKind" IN ('LinePercent', 'LineAmount')) AND ("OfferDiscount" = 0 OR "OfferId" IS NOT NULL)) NOT VALID,
                  ADD CONSTRAINT "FK_SalesInvoiceLines_Offers_OfferId" FOREIGN KEY ("OfferId") REFERENCES "Offers" ("Id") ON DELETE RESTRICT NOT VALID;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // An invoice that used an offer would lose the reason for its discount: refuse. The real rollback is the pre-deploy snapshot (D10).
            migrationBuilder.Sql("""
                DO $g$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "SalesInvoices" WHERE "BillOfferId" IS NOT NULL) OR EXISTS (SELECT 1 FROM "SalesInvoiceLines" WHERE "OfferId" IS NOT NULL) THEN
                        RAISE EXCEPTION 'AddOffers: invoices use offers; restore the pre-deploy snapshot instead of migrating down.';
                    END IF;
                END $g$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoiceLines_Offers_OfferId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoices_Offers_CompanyId_BillOfferId",
                table: "SalesInvoices");

            migrationBuilder.DropTable(
                name: "OfferBranches");

            migrationBuilder.DropTable(
                name: "OfferPriceLevels");

            migrationBuilder.DropTable(
                name: "OfferTargets");

            migrationBuilder.DropTable(
                name: "Offers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoices_BillOffer_Snapshot",
                table: "SalesInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_Discounts_WithinGross",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_Offer_Snapshot",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLines_OfferAmounts_NonNegative",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "BillOfferAmount",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "BillOfferId",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "BillOfferKind",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "BillOfferMinAmount",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "BillOfferName",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "BillOfferValue",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "BillOfferShare",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "OfferDiscount",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "OfferId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "OfferKind",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "OfferName",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "OfferValue",
                table: "SalesInvoiceLines");
        }
    }
}

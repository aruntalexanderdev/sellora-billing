using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMarginTools : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChangeSource",
                table: "SellingPrices",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ClosedByUserId",
                table: "SellingPrices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PriceChangeBatchId",
                table: "SellingPrices",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CostVariances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceType = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceNo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BaseQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CostVariances", x => x.Id);
                    table.CheckConstraint("CK_CostVariances_SourceType_Valid", "\"SourceType\" IN ('LandedCost', 'LandedCostReversal', 'PurchaseReturn', 'SalesReturn')");
                    table.ForeignKey(
                        name: "FK_CostVariances_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CostVariances_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CostVariances_Products_CompanyId_ProductId",
                        columns: x => new { x.CompanyId, x.ProductId },
                        principalTable: "Products",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CostVariances_PurchaseBatches_CompanyId_PurchaseBatchId",
                        columns: x => new { x.CompanyId, x.PurchaseBatchId },
                        principalTable: "PurchaseBatches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CostVariances_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MarkupRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubcategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    PriceLevel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    MarkupPercent = table.Column<decimal>(type: "numeric(9,4)", nullable: false),
                    CostBasis = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "LatestLandedCost"),
                    RoundingMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    RoundingDirection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarkupRules", x => x.Id);
                    table.CheckConstraint("CK_MarkupRules_CostBasis_Valid", "\"CostBasis\" IN ('LatestLandedCost')");
                    table.CheckConstraint("CK_MarkupRules_MarkupPercent_Range", "\"MarkupPercent\" >= 0 AND \"MarkupPercent\" <= 1000");
                    table.CheckConstraint("CK_MarkupRules_PriceLevel_Valid", "\"PriceLevel\" IS NULL OR \"PriceLevel\" IN ('Retail', 'Wholesale', 'Special')");
                    table.CheckConstraint("CK_MarkupRules_RoundingDirection_Valid", "\"RoundingDirection\" IN ('Nearest', 'Up')");
                    table.CheckConstraint("CK_MarkupRules_RoundingMode_Valid", "\"RoundingMode\" IN ('None', 'Nearest005', 'Nearest1', 'EndIn9')");
                    table.ForeignKey(
                        name: "FK_MarkupRules_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarkupRules_ProductCategories_CompanyId_CategoryId",
                        columns: x => new { x.CompanyId, x.CategoryId },
                        principalTable: "ProductCategories",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarkupRules_ProductSubcategories_CompanyId_CategoryId_SubcategoryId",
                        columns: x => new { x.CompanyId, x.CategoryId, x.SubcategoryId },
                        principalTable: "ProductSubcategories",
                        principalColumns: new[] { "CompanyId", "CategoryId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarkupRules_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MarkupRules_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PriceChangeBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Method = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Percent = table.Column<decimal>(type: "numeric(9,4)", nullable: true),
                    RoundingMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    RoundingDirection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    PriceLevel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    FiltersJson = table.Column<string>(type: "jsonb", nullable: false),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AppliedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedBelowCost = table.Column<bool>(type: "boolean", nullable: false),
                    TotalCount = table.Column<int>(type: "integer", nullable: false),
                    ChangedCount = table.Column<int>(type: "integer", nullable: false),
                    UnchangedCount = table.Column<int>(type: "integer", nullable: false),
                    SkippedCount = table.Column<int>(type: "integer", nullable: false),
                    AppliedCount = table.Column<int>(type: "integer", nullable: false),
                    StaleCount = table.Column<int>(type: "integer", nullable: false),
                    FailedCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceChangeBatches", x => x.Id);
                    table.CheckConstraint("CK_PriceChangeBatches_Counts_NonNegative", "\"TotalCount\" >= 0 AND \"ChangedCount\" >= 0 AND \"UnchangedCount\" >= 0 AND \"SkippedCount\" >= 0 AND \"AppliedCount\" >= 0 AND \"StaleCount\" >= 0 AND \"FailedCount\" >= 0");
                    table.CheckConstraint("CK_PriceChangeBatches_Method_Valid", "\"Method\" IN ('OverCost', 'BelowMrp', 'AdjustPercent', 'MarkupRule')");
                    table.CheckConstraint("CK_PriceChangeBatches_PriceLevel_Valid", "\"PriceLevel\" IN ('Retail', 'Wholesale', 'Special')");
                    table.CheckConstraint("CK_PriceChangeBatches_RoundingDirection_Valid", "\"RoundingDirection\" IS NULL OR \"RoundingDirection\" IN ('Nearest', 'Up')");
                    table.CheckConstraint("CK_PriceChangeBatches_RoundingMode_Valid", "\"RoundingMode\" IS NULL OR \"RoundingMode\" IN ('None', 'Nearest005', 'Nearest1', 'EndIn9')");
                    table.CheckConstraint("CK_PriceChangeBatches_Status_Valid", "\"Status\" IN ('Previewed', 'Applying', 'Applied', 'Expired')");
                    table.ForeignKey(
                        name: "FK_PriceChangeBatches_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PriceChangeBatches_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PriceChangeBatches_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseChargeTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    IsSystem = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseChargeTypes", x => x.Id);
                    table.UniqueConstraint("AK_PurchaseChargeTypes_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_PurchaseChargeTypes_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseCostAdjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    AdjustmentNo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReversesAdjustmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    AdjustmentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    CapitalisedAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    VarianceAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseCostAdjustments", x => x.Id);
                    table.UniqueConstraint("AK_PurchaseCostAdjustments_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PurchaseCostAdjustments_Kind_Reverses", "(\"Kind\" = 'Reversal') = (\"ReversesAdjustmentId\" IS NOT NULL)");
                    table.CheckConstraint("CK_PurchaseCostAdjustments_Kind_Valid", "\"Kind\" IN ('Charge', 'Reversal')");
                    table.CheckConstraint("CK_PurchaseCostAdjustments_Total_Split", "\"TotalAmount\" = \"CapitalisedAmount\" + \"VarianceAmount\"");
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustments_Branches_CompanyId_BranchId",
                        columns: x => new { x.CompanyId, x.BranchId },
                        principalTable: "Branches",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustments_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustments_PurchaseCostAdjustments_Reverses",
                        columns: x => new { x.CompanyId, x.ReversesAdjustmentId },
                        principalTable: "PurchaseCostAdjustments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustments_PurchaseOrders_CompanyId_PurchaseOrderId",
                        columns: x => new { x.CompanyId, x.PurchaseOrderId },
                        principalTable: "PurchaseOrders",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustments_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PriceChangeBatchLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductUnitId = table.Column<Guid>(type: "uuid", nullable: false),
                    OldPrice = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    NewPrice = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    CostPerUnit = table.Column<decimal>(type: "numeric(18,6)", nullable: true),
                    Mrp = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    MarginPercent = table.Column<decimal>(type: "numeric(9,2)", nullable: true),
                    CappedAtMrp = table.Column<bool>(type: "boolean", nullable: false),
                    BelowCost = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SellingPriceId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceChangeBatchLines", x => x.Id);
                    table.CheckConstraint("CK_PriceChangeBatchLines_Status_Valid", "\"Status\" IN ('Pending', 'Unchanged', 'Skipped', 'Applied', 'Stale', 'Failed')");
                    table.ForeignKey(
                        name: "FK_PriceChangeBatchLines_PriceChangeBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "PriceChangeBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PriceChangeBatchLines_ProductUnits_ProductUnitId",
                        column: x => x.ProductUnitId,
                        principalTable: "ProductUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PriceChangeBatchLines_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PriceChangeBatchLines_SellingPrices_SellingPriceId",
                        column: x => x.SellingPriceId,
                        principalTable: "SellingPrices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    CostAdjustmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChargeTypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargeTypeName = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    OriginalAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    AllocationBasis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Value"),
                    SupplierBillRef = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    SortOrder = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseCharges", x => x.Id);
                    table.CheckConstraint("CK_PurchaseCharges_AllocationBasis_Valid", "\"AllocationBasis\" IN ('Value', 'Quantity')");
                    table.CheckConstraint("CK_PurchaseCharges_Amount_NonNegative", "\"Amount\" >= 0 OR \"CostAdjustmentId\" IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_PurchaseCharges_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCharges_PurchaseChargeTypes_CompanyId_ChargeTypeId",
                        columns: x => new { x.CompanyId, x.ChargeTypeId },
                        principalTable: "PurchaseChargeTypes",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCharges_PurchaseCostAdjustments_CompanyId_CostAdjustmentId",
                        columns: x => new { x.CompanyId, x.CostAdjustmentId },
                        principalTable: "PurchaseCostAdjustments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCharges_PurchaseOrders_CompanyId_PurchaseOrderId",
                        columns: x => new { x.CompanyId, x.PurchaseOrderId },
                        principalTable: "PurchaseOrders",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseCostAdjustmentLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AdjustmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    StockLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AllocatedAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: true),
                    BaseQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false),
                    UnitCostBefore = table.Column<decimal>(type: "numeric(18,6)", nullable: false),
                    UnitCostAfter = table.Column<decimal>(type: "numeric(18,6)", nullable: false),
                    ValueChange = table.Column<decimal>(type: "numeric(18,4)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseCostAdjustmentLines", x => x.Id);
                    table.CheckConstraint("CK_PurchaseCostAdjustmentLines_BaseQty_NonNegative", "\"BaseQty\" >= 0");
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustmentLines_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustmentLines_PurchaseBatches_BatchId",
                        column: x => x.PurchaseBatchId,
                        principalTable: "PurchaseBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustmentLines_PurchaseCostAdjustments_AdjustmentId",
                        column: x => x.AdjustmentId,
                        principalTable: "PurchaseCostAdjustments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustmentLines_PurchaseOrderLines_LineId",
                        column: x => x.PurchaseOrderLineId,
                        principalTable: "PurchaseOrderLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCostAdjustmentLines_StockLocations_StockLocationId",
                        column: x => x.StockLocationId,
                        principalTable: "StockLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseChargeAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseOrderLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    OriginalAmount = table.Column<decimal>(type: "numeric(18,4)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseChargeAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PurchaseChargeAllocations_PurchaseCharges_PurchaseChargeId",
                        column: x => x.PurchaseChargeId,
                        principalTable: "PurchaseCharges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PurchaseChargeAllocations_PurchaseOrderLines_LineId",
                        column: x => x.PurchaseOrderLineId,
                        principalTable: "PurchaseOrderLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SellingPrices_ClosedByUserId",
                table: "SellingPrices",
                column: "ClosedByUserId",
                filter: "\"ClosedByUserId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SellingPrices_EffectiveFrom",
                table: "SellingPrices",
                column: "EffectiveFrom");

            migrationBuilder.CreateIndex(
                name: "IX_SellingPrices_EffectiveTo",
                table: "SellingPrices",
                column: "EffectiveTo",
                filter: "\"EffectiveTo\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SellingPrices_PriceChangeBatchId",
                table: "SellingPrices",
                column: "PriceChangeBatchId",
                filter: "\"PriceChangeBatchId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SellingPrices_ChangeSource_Valid",
                table: "SellingPrices",
                sql: "\"ChangeSource\" IS NULL OR \"ChangeSource\" IN ('Manual', 'Bulk', 'Rule')");

            migrationBuilder.CreateIndex(
                name: "IX_CostVariances_CompanyId_BranchId_OccurredAt",
                table: "CostVariances",
                columns: new[] { "CompanyId", "BranchId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CostVariances_CompanyId_ProductId",
                table: "CostVariances",
                columns: new[] { "CompanyId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_CostVariances_CompanyId_PurchaseBatchId",
                table: "CostVariances",
                columns: new[] { "CompanyId", "PurchaseBatchId" });

            migrationBuilder.CreateIndex(
                name: "IX_CostVariances_SourceType_SourceId",
                table: "CostVariances",
                columns: new[] { "SourceType", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_CostVariances_UserId",
                table: "CostVariances",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_MarkupRules_CompanyId_CategoryId_SubcategoryId",
                table: "MarkupRules",
                columns: new[] { "CompanyId", "CategoryId", "SubcategoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_MarkupRules_CreatedByUserId",
                table: "MarkupRules",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MarkupRules_UpdatedByUserId",
                table: "MarkupRules",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_MarkupRules_ActiveKey",
                table: "MarkupRules",
                columns: new[] { "CompanyId", "CategoryId", "SubcategoryId", "PriceLevel" },
                unique: true,
                filter: "\"IsActive\"")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatches_CompanyId_BranchId",
                table: "PriceChangeBatches",
                columns: new[] { "CompanyId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatches_CompanyId_CreatedAt",
                table: "PriceChangeBatches",
                columns: new[] { "CompanyId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatches_CreatedByUserId",
                table: "PriceChangeBatches",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatchLines_BatchId_Status",
                table: "PriceChangeBatchLines",
                columns: new[] { "BatchId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatchLines_ProductId",
                table: "PriceChangeBatchLines",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatchLines_ProductUnitId",
                table: "PriceChangeBatchLines",
                column: "ProductUnitId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceChangeBatchLines_SellingPriceId",
                table: "PriceChangeBatchLines",
                column: "SellingPriceId",
                filter: "\"SellingPriceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_PriceChangeBatchLines_Batch_ProductUnit",
                table: "PriceChangeBatchLines",
                columns: new[] { "BatchId", "ProductUnitId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseChargeAllocations_PurchaseOrderLineId",
                table: "PurchaseChargeAllocations",
                column: "PurchaseOrderLineId");

            migrationBuilder.CreateIndex(
                name: "UX_PurchaseChargeAllocations_Charge_Line",
                table: "PurchaseChargeAllocations",
                columns: new[] { "PurchaseChargeId", "PurchaseOrderLineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCharges_CompanyId_ChargeTypeId",
                table: "PurchaseCharges",
                columns: new[] { "CompanyId", "ChargeTypeId" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCharges_CompanyId_CostAdjustmentId",
                table: "PurchaseCharges",
                columns: new[] { "CompanyId", "CostAdjustmentId" },
                filter: "\"CostAdjustmentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCharges_CompanyId_PurchaseOrderId",
                table: "PurchaseCharges",
                columns: new[] { "CompanyId", "PurchaseOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCharges_PurchaseOrderId",
                table: "PurchaseCharges",
                column: "PurchaseOrderId");

            migrationBuilder.CreateIndex(
                name: "UX_PurchaseChargeTypes_CompanyId_Code",
                table: "PurchaseChargeTypes",
                columns: new[] { "CompanyId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustmentLines_AdjustmentId",
                table: "PurchaseCostAdjustmentLines",
                column: "AdjustmentId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustmentLines_ProductId",
                table: "PurchaseCostAdjustmentLines",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustmentLines_PurchaseBatchId",
                table: "PurchaseCostAdjustmentLines",
                column: "PurchaseBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustmentLines_PurchaseOrderLineId",
                table: "PurchaseCostAdjustmentLines",
                column: "PurchaseOrderLineId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustmentLines_StockLocationId",
                table: "PurchaseCostAdjustmentLines",
                column: "StockLocationId",
                filter: "\"StockLocationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustments_CompanyId_BranchId_AdjustmentDate",
                table: "PurchaseCostAdjustments",
                columns: new[] { "CompanyId", "BranchId", "AdjustmentDate" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustments_CompanyId_PurchaseOrderId",
                table: "PurchaseCostAdjustments",
                columns: new[] { "CompanyId", "PurchaseOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustments_CompanyId_ReversesAdjustmentId",
                table: "PurchaseCostAdjustments",
                columns: new[] { "CompanyId", "ReversesAdjustmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCostAdjustments_CreatedByUserId",
                table: "PurchaseCostAdjustments",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_PurchaseCostAdjustments_CompanyId_AdjustmentNo",
                table: "PurchaseCostAdjustments",
                columns: new[] { "CompanyId", "AdjustmentNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_PurchaseCostAdjustments_ReversesAdjustmentId",
                table: "PurchaseCostAdjustments",
                column: "ReversesAdjustmentId",
                unique: true,
                filter: "\"ReversesAdjustmentId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_SellingPrices_PriceChangeBatches_PriceChangeBatchId",
                table: "SellingPrices",
                column: "PriceChangeBatchId",
                principalTable: "PriceChangeBatches",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_SellingPrices_Users_ClosedByUserId",
                table: "SellingPrices",
                column: "ClosedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Seed the four charge types for every existing company (new companies: PlatformService and DbSeeder). Idempotent.
            // No purchase backfill (E11): old purchases keep PurchaseOrders.BillCharges and get no charge rows.
            migrationBuilder.Sql("""
                INSERT INTO "PurchaseChargeTypes" ("Id", "CompanyId", "Code", "Name", "IsSystem", "IsActive", "SortOrder")
                SELECT gen_random_uuid(), c."Id", v.code, v.name, v.is_system, TRUE, v.sort
                FROM "Companies" c
                CROSS JOIN (VALUES ('Freight', 'Freight', FALSE, 1), ('LoadingUnloading', 'Loading / Unloading', FALSE, 2), ('Packing', 'Packing', FALSE, 3), ('Other', 'Other', TRUE, 4)) AS v(code, name, is_system, sort)
                ON CONFLICT ("CompanyId", "Code") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        // Lossy once charges, adjustments or price runs exist: batch costs adjusted by landed-cost documents are NOT reverted. The real rollback is the pre-deploy snapshot (D10).
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SellingPrices_PriceChangeBatches_PriceChangeBatchId",
                table: "SellingPrices");

            migrationBuilder.DropForeignKey(
                name: "FK_SellingPrices_Users_ClosedByUserId",
                table: "SellingPrices");

            migrationBuilder.DropTable(
                name: "CostVariances");

            migrationBuilder.DropTable(
                name: "MarkupRules");

            migrationBuilder.DropTable(
                name: "PriceChangeBatchLines");

            migrationBuilder.DropTable(
                name: "PurchaseChargeAllocations");

            migrationBuilder.DropTable(
                name: "PurchaseCostAdjustmentLines");

            migrationBuilder.DropTable(
                name: "PriceChangeBatches");

            migrationBuilder.DropTable(
                name: "PurchaseCharges");

            migrationBuilder.DropTable(
                name: "PurchaseChargeTypes");

            migrationBuilder.DropTable(
                name: "PurchaseCostAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_SellingPrices_ClosedByUserId",
                table: "SellingPrices");

            migrationBuilder.DropIndex(
                name: "IX_SellingPrices_EffectiveFrom",
                table: "SellingPrices");

            migrationBuilder.DropIndex(
                name: "IX_SellingPrices_EffectiveTo",
                table: "SellingPrices");

            migrationBuilder.DropIndex(
                name: "IX_SellingPrices_PriceChangeBatchId",
                table: "SellingPrices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SellingPrices_ChangeSource_Valid",
                table: "SellingPrices");

            migrationBuilder.DropColumn(
                name: "ChangeSource",
                table: "SellingPrices");

            migrationBuilder.DropColumn(
                name: "ClosedByUserId",
                table: "SellingPrices");

            migrationBuilder.DropColumn(
                name: "PriceChangeBatchId",
                table: "SellingPrices");
        }
    }
}

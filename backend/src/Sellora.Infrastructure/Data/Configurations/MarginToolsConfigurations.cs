using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

// R3c margin tools (docs/features/r3c-margin-tools.md, "Database design"). Same-company composite FKs are navigation-less where the
// parent is filtered; FK names are explicit wherever the default would exceed PostgreSQL's 63-character identifier limit.

/// <summary>R3c: company catalogue of bill-level charge types (Freight, LoadingUnloading, Packing, Other).</summary>
public class PurchaseChargeTypeConfiguration : IEntityTypeConfiguration<PurchaseChargeType>
{
    public void Configure(EntityTypeBuilder<PurchaseChargeType> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Code).HasMaxLength(32).IsRequired();
        builder.Property(t => t.Name).HasMaxLength(60).IsRequired();
        // Target of the same-company FK from PurchaseCharges.
        builder.HasAlternateKey(t => new { t.CompanyId, t.Id });
        builder.HasIndex(t => new { t.CompanyId, t.Code }, "UX_PurchaseChargeTypes_CompanyId_Code").IsUnique();
    }
}

/// <summary>R3c: a typed bill-level charge, entered at purchase create or by a late landed-cost document.</summary>
public class PurchaseChargeConfiguration : IEntityTypeConfiguration<PurchaseCharge>
{
    public void Configure(EntityTypeBuilder<PurchaseCharge> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.ChargeTypeName).HasMaxLength(60).IsRequired();
        builder.Property(c => c.Amount).HasColumnType("numeric(18,4)");
        builder.Property(c => c.OriginalAmount).HasColumnType("numeric(18,4)");
        builder.Property(c => c.AllocationBasis).HasConversion<string>().HasMaxLength(16).HasDefaultValue(AllocationBasis.Value);
        builder.Property(c => c.SupplierBillRef).HasMaxLength(60);

        // Cascade: charges entered at create go with their purchase. Same-company composite FK, navigation-less.
        builder.HasOne<PurchaseOrder>().WithMany().HasForeignKey(c => new { c.CompanyId, c.PurchaseOrderId })
            .HasPrincipalKey(p => new { p.CompanyId, p.Id }).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_PurchaseCharges_PurchaseOrders_CompanyId_PurchaseOrderId");
        builder.HasOne<PurchaseChargeType>().WithMany().HasForeignKey(c => new { c.CompanyId, c.ChargeTypeId })
            .HasPrincipalKey(t => new { t.CompanyId, t.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCharges_PurchaseChargeTypes_CompanyId_ChargeTypeId");
        // NULL CostAdjustmentId = entered at create; the composite FK is not checked then (MATCH SIMPLE).
        builder.HasOne(c => c.CostAdjustment).WithMany().HasForeignKey(c => new { c.CompanyId, c.CostAdjustmentId })
            .HasPrincipalKey(a => new { a.CompanyId, a.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCharges_PurchaseCostAdjustments_CompanyId_CostAdjustmentId");

        builder.HasIndex(c => c.PurchaseOrderId, "IX_PurchaseCharges_PurchaseOrderId");
        builder.HasIndex(c => new { c.CompanyId, c.ChargeTypeId }, "IX_PurchaseCharges_CompanyId_ChargeTypeId");
        builder.HasIndex(c => new { c.CompanyId, c.CostAdjustmentId }, "IX_PurchaseCharges_CompanyId_CostAdjustmentId").HasFilter("\"CostAdjustmentId\" IS NOT NULL");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PurchaseCharges_AllocationBasis_Valid", PrintCheck.In<AllocationBasis>("AllocationBasis"));
            // Negative only on a charge of a reversal document. That the document is a Reversal is checked by the service (no cross-table CHECK).
            t.HasCheckConstraint("CK_PurchaseCharges_Amount_NonNegative", "\"Amount\" >= 0 OR \"CostAdjustmentId\" IS NOT NULL");
        });
    }
}

/// <summary>R3c: the share of a charge on one purchase line.</summary>
public class PurchaseChargeAllocationConfiguration : IEntityTypeConfiguration<PurchaseChargeAllocation>
{
    public void Configure(EntityTypeBuilder<PurchaseChargeAllocation> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Amount).HasColumnType("numeric(18,4)");
        builder.Property(a => a.OriginalAmount).HasColumnType("numeric(18,4)");

        builder.HasOne(a => a.PurchaseCharge).WithMany(c => c.Allocations).HasForeignKey(a => a.PurchaseChargeId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_PurchaseChargeAllocations_PurchaseCharges_PurchaseChargeId");
        builder.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(a => a.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseChargeAllocations_PurchaseOrderLines_LineId");

        builder.HasIndex(a => new { a.PurchaseChargeId, a.PurchaseOrderLineId }, "UX_PurchaseChargeAllocations_Charge_Line").IsUnique();
        builder.HasIndex(a => a.PurchaseOrderLineId, "IX_PurchaseChargeAllocations_PurchaseOrderLineId");
    }
}

/// <summary>R3c: late landed-cost document (value ledger only).</summary>
public class PurchaseCostAdjustmentConfiguration : IEntityTypeConfiguration<PurchaseCostAdjustment>
{
    public void Configure(EntityTypeBuilder<PurchaseCostAdjustment> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.AdjustmentNo).HasMaxLength(40).IsRequired();
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.Reason).HasMaxLength(300).IsRequired();
        builder.Property(a => a.TotalAmount).HasColumnType("numeric(18,4)");
        builder.Property(a => a.CapitalisedAmount).HasColumnType("numeric(18,4)");
        builder.Property(a => a.VarianceAmount).HasColumnType("numeric(18,4)");

        // Target of the same-company FKs from PurchaseCharges and the self reference.
        builder.HasAlternateKey(a => new { a.CompanyId, a.Id });
        builder.HasIndex(a => new { a.CompanyId, a.AdjustmentNo }, "UX_PurchaseCostAdjustments_CompanyId_AdjustmentNo").IsUnique();
        // A document is reversed at most once.
        builder.HasIndex(a => a.ReversesAdjustmentId, "UX_PurchaseCostAdjustments_ReversesAdjustmentId").IsUnique().HasFilter("\"ReversesAdjustmentId\" IS NOT NULL");
        builder.HasIndex(a => new { a.CompanyId, a.PurchaseOrderId }, "IX_PurchaseCostAdjustments_CompanyId_PurchaseOrderId");
        builder.HasIndex(a => new { a.CompanyId, a.BranchId, a.AdjustmentDate }, "IX_PurchaseCostAdjustments_CompanyId_BranchId_AdjustmentDate");

        builder.HasOne<Branch>().WithMany().HasForeignKey(a => new { a.CompanyId, a.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustments_Branches_CompanyId_BranchId");
        builder.HasOne<PurchaseOrder>().WithMany().HasForeignKey(a => new { a.CompanyId, a.PurchaseOrderId })
            .HasPrincipalKey(p => new { p.CompanyId, p.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustments_PurchaseOrders_CompanyId_PurchaseOrderId");
        builder.HasOne<PurchaseCostAdjustment>().WithMany().HasForeignKey(a => new { a.CompanyId, a.ReversesAdjustmentId })
            .HasPrincipalKey(a => new { a.CompanyId, a.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustments_PurchaseCostAdjustments_Reverses");
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.CreatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustments_Users_CreatedByUserId");
        builder.HasIndex(a => a.CreatedByUserId, "IX_PurchaseCostAdjustments_CreatedByUserId");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PurchaseCostAdjustments_Kind_Valid", PrintCheck.In<PurchaseCostAdjustmentKind>("Kind"));
            // A reversal names the document it reverses, and only a reversal does.
            t.HasCheckConstraint("CK_PurchaseCostAdjustments_Kind_Reverses", "(\"Kind\" = 'Reversal') = (\"ReversesAdjustmentId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_PurchaseCostAdjustments_Total_Split", "\"TotalAmount\" = \"CapitalisedAmount\" + \"VarianceAmount\"");
        });
    }
}

/// <summary>R3c: per batch and location row of a landed-cost document.</summary>
public class PurchaseCostAdjustmentLineConfiguration : IEntityTypeConfiguration<PurchaseCostAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<PurchaseCostAdjustmentLine> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.AllocatedAmount).HasColumnType("numeric(18,4)");
        builder.Property(l => l.BaseQty).HasColumnType("numeric(18,3)");
        builder.Property(l => l.UnitCostBefore).HasColumnType("numeric(18,6)");
        builder.Property(l => l.UnitCostAfter).HasColumnType("numeric(18,6)");
        builder.Property(l => l.ValueChange).HasColumnType("numeric(18,4)");

        builder.HasOne(l => l.Adjustment).WithMany(a => a.Lines).HasForeignKey(l => l.AdjustmentId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_PurchaseCostAdjustmentLines_PurchaseCostAdjustments_AdjustmentId");
        builder.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(l => l.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustmentLines_PurchaseOrderLines_LineId");
        builder.HasOne<PurchaseBatch>().WithMany().HasForeignKey(l => l.PurchaseBatchId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustmentLines_PurchaseBatches_BatchId");
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustmentLines_Products_ProductId");
        // NULL location = the batch's sold or returned remainder.
        builder.HasOne<StockLocation>().WithMany().HasForeignKey(l => l.StockLocationId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PurchaseCostAdjustmentLines_StockLocations_StockLocationId");

        builder.HasIndex(l => l.AdjustmentId, "IX_PurchaseCostAdjustmentLines_AdjustmentId");
        builder.HasIndex(l => l.PurchaseBatchId, "IX_PurchaseCostAdjustmentLines_PurchaseBatchId");
        builder.HasIndex(l => l.PurchaseOrderLineId, "IX_PurchaseCostAdjustmentLines_PurchaseOrderLineId");
        builder.HasIndex(l => l.ProductId, "IX_PurchaseCostAdjustmentLines_ProductId");
        builder.HasIndex(l => l.StockLocationId, "IX_PurchaseCostAdjustmentLines_StockLocationId").HasFilter("\"StockLocationId\" IS NOT NULL");

        builder.ToTable(t => t.HasCheckConstraint("CK_PurchaseCostAdjustmentLines_BaseQty_NonNegative", "\"BaseQty\" >= 0"));
    }
}

/// <summary>R3c: append-only signed cost variance.</summary>
public class CostVarianceConfiguration : IEntityTypeConfiguration<CostVariance>
{
    public void Configure(EntityTypeBuilder<CostVariance> builder)
    {
        builder.HasKey(v => v.Id);
        builder.Property(v => v.SourceType).HasConversion<string>().HasMaxLength(24);
        builder.Property(v => v.SourceNo).HasMaxLength(40).IsRequired();
        builder.Property(v => v.BaseQty).HasColumnType("numeric(18,3)");
        builder.Property(v => v.Amount).HasColumnType("numeric(18,4)");

        builder.HasOne<Branch>().WithMany().HasForeignKey(v => new { v.CompanyId, v.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_CostVariances_Branches_CompanyId_BranchId");
        builder.HasOne<Product>().WithMany().HasForeignKey(v => new { v.CompanyId, v.ProductId })
            .HasPrincipalKey(p => new { p.CompanyId, p.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_CostVariances_Products_CompanyId_ProductId");
        builder.HasOne<PurchaseBatch>().WithMany().HasForeignKey(v => new { v.CompanyId, v.PurchaseBatchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_CostVariances_PurchaseBatches_CompanyId_PurchaseBatchId");
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.UserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_CostVariances_Users_UserId");

        builder.HasIndex(v => new { v.CompanyId, v.BranchId, v.OccurredAt }, "IX_CostVariances_CompanyId_BranchId_OccurredAt");
        builder.HasIndex(v => new { v.SourceType, v.SourceId }, "IX_CostVariances_SourceType_SourceId");
        builder.HasIndex(v => new { v.CompanyId, v.ProductId }, "IX_CostVariances_CompanyId_ProductId");
        builder.HasIndex(v => new { v.CompanyId, v.PurchaseBatchId }, "IX_CostVariances_CompanyId_PurchaseBatchId");
        builder.HasIndex(v => v.UserId, "IX_CostVariances_UserId");

        builder.ToTable(t => t.HasCheckConstraint("CK_CostVariances_SourceType_Valid", PrintCheck.In<CostVarianceSourceType>("SourceType")));
    }
}

/// <summary>R3c: company-level markup rule per category / subcategory / price level.</summary>
public class MarkupRuleConfiguration : IEntityTypeConfiguration<MarkupRule>
{
    public void Configure(EntityTypeBuilder<MarkupRule> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.PriceLevel).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.MarkupPercent).HasColumnType("numeric(9,4)");
        builder.Property(r => r.CostBasis).HasConversion<string>().HasMaxLength(24).HasDefaultValue(MarkupCostBasis.LatestLandedCost);
        builder.Property(r => r.RoundingMode).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.RoundingDirection).HasConversion<string>().HasMaxLength(16);

        // Same-company category, and a subcategory that belongs to that category (its alternate key is (CompanyId, CategoryId, Id)).
        builder.HasOne<ProductCategory>().WithMany().HasForeignKey(r => new { r.CompanyId, r.CategoryId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_MarkupRules_ProductCategories_CompanyId_CategoryId");
        builder.HasOne<ProductSubcategory>().WithMany().HasForeignKey(r => new { r.CompanyId, r.CategoryId, r.SubcategoryId })
            .HasPrincipalKey(s => new { s.CompanyId, s.CategoryId, s.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_MarkupRules_ProductSubcategories_CompanyId_CategoryId_SubcategoryId");
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.CreatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_MarkupRules_Users_CreatedByUserId");
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_MarkupRules_Users_UpdatedByUserId");
        builder.HasIndex(r => r.CreatedByUserId, "IX_MarkupRules_CreatedByUserId");
        builder.HasIndex(r => r.UpdatedByUserId, "IX_MarkupRules_UpdatedByUserId");
        builder.HasIndex(r => new { r.CompanyId, r.CategoryId, r.SubcategoryId }, "IX_MarkupRules_CompanyId_CategoryId_SubcategoryId");

        // AC-4: one active rule per key, NULL subcategory / level compared as equal (PostgreSQL 15+ NULLS NOT DISTINCT).
        builder.HasIndex(r => new { r.CompanyId, r.CategoryId, r.SubcategoryId, r.PriceLevel }, "UX_MarkupRules_ActiveKey")
            .IsUnique().AreNullsDistinct(false).HasFilter("\"IsActive\"");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_MarkupRules_MarkupPercent_Range", "\"MarkupPercent\" >= 0 AND \"MarkupPercent\" <= 1000");
            t.HasCheckConstraint("CK_MarkupRules_PriceLevel_Valid", PrintCheck.In<PriceLevel>("PriceLevel", nullable: true));
            t.HasCheckConstraint("CK_MarkupRules_CostBasis_Valid", PrintCheck.In<MarkupCostBasis>("CostBasis"));
            t.HasCheckConstraint("CK_MarkupRules_RoundingMode_Valid", PrintCheck.In<MarkupRoundingMode>("RoundingMode"));
            t.HasCheckConstraint("CK_MarkupRules_RoundingDirection_Valid", PrintCheck.In<RoundingDirection>("RoundingDirection"));
        });
    }
}

/// <summary>R3c: a saved bulk price run.</summary>
public class PriceChangeBatchConfiguration : IEntityTypeConfiguration<PriceChangeBatch>
{
    public void Configure(EntityTypeBuilder<PriceChangeBatch> builder)
    {
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(b => b.Method).HasConversion<string>().HasMaxLength(16);
        builder.Property(b => b.Percent).HasColumnType("numeric(9,4)");
        builder.Property(b => b.RoundingMode).HasConversion<string>().HasMaxLength(16);
        builder.Property(b => b.RoundingDirection).HasConversion<string>().HasMaxLength(16);
        builder.Property(b => b.PriceLevel).HasConversion<string>().HasMaxLength(16);
        builder.Property(b => b.FiltersJson).HasColumnType("jsonb").IsRequired();
        builder.Property(b => b.Reason).HasMaxLength(300).IsRequired();

        // NULL BranchId = company prices (composite FK not checked then).
        builder.HasOne<Branch>().WithMany().HasForeignKey(b => new { b.CompanyId, b.BranchId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PriceChangeBatches_Branches_CompanyId_BranchId");
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.CreatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PriceChangeBatches_Users_CreatedByUserId");
        builder.HasIndex(b => b.CreatedByUserId, "IX_PriceChangeBatches_CreatedByUserId");
        builder.HasIndex(b => new { b.CompanyId, b.BranchId }, "IX_PriceChangeBatches_CompanyId_BranchId");
        builder.HasIndex(b => new { b.CompanyId, b.CreatedAt }, "IX_PriceChangeBatches_CompanyId_CreatedAt");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PriceChangeBatches_Status_Valid", PrintCheck.In<PriceChangeBatchStatus>("Status"));
            t.HasCheckConstraint("CK_PriceChangeBatches_Method_Valid", PrintCheck.In<PriceChangeMethod>("Method"));
            t.HasCheckConstraint("CK_PriceChangeBatches_PriceLevel_Valid", PrintCheck.In<PriceLevel>("PriceLevel"));
            t.HasCheckConstraint("CK_PriceChangeBatches_RoundingMode_Valid", PrintCheck.In<MarkupRoundingMode>("RoundingMode", nullable: true));
            t.HasCheckConstraint("CK_PriceChangeBatches_RoundingDirection_Valid", PrintCheck.In<RoundingDirection>("RoundingDirection", nullable: true));
            t.HasCheckConstraint("CK_PriceChangeBatches_Counts_NonNegative",
                "\"TotalCount\" >= 0 AND \"ChangedCount\" >= 0 AND \"UnchangedCount\" >= 0 AND \"SkippedCount\" >= 0 AND \"AppliedCount\" >= 0 AND \"StaleCount\" >= 0 AND \"FailedCount\" >= 0");
        });
    }
}

/// <summary>R3c: one product unit of a bulk price run.</summary>
public class PriceChangeBatchLineConfiguration : IEntityTypeConfiguration<PriceChangeBatchLine>
{
    public void Configure(EntityTypeBuilder<PriceChangeBatchLine> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.OldPrice).HasColumnType("numeric(18,4)");
        builder.Property(l => l.NewPrice).HasColumnType("numeric(18,4)");
        builder.Property(l => l.CostPerUnit).HasColumnType("numeric(18,6)");
        builder.Property(l => l.Mrp).HasColumnType("numeric(18,4)");
        builder.Property(l => l.MarginPercent).HasColumnType("numeric(9,2)");
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(l => l.Reason).HasMaxLength(40);

        builder.HasOne(l => l.Batch).WithMany(b => b.Lines).HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_PriceChangeBatchLines_PriceChangeBatches_BatchId");
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PriceChangeBatchLines_Products_ProductId");
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(l => l.ProductUnitId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PriceChangeBatchLines_ProductUnits_ProductUnitId");
        // SetNull: price rows are history and never deleted by the app, but the data reset clears both tables in one go.
        builder.HasOne<SellingPrice>().WithMany().HasForeignKey(l => l.SellingPriceId).IsRequired(false).OnDelete(DeleteBehavior.SetNull)
            .HasConstraintName("FK_PriceChangeBatchLines_SellingPrices_SellingPriceId");

        builder.HasIndex(l => new { l.BatchId, l.ProductUnitId }, "UX_PriceChangeBatchLines_Batch_ProductUnit").IsUnique();
        builder.HasIndex(l => new { l.BatchId, l.Status }, "IX_PriceChangeBatchLines_BatchId_Status");
        builder.HasIndex(l => l.ProductId, "IX_PriceChangeBatchLines_ProductId");
        builder.HasIndex(l => l.ProductUnitId, "IX_PriceChangeBatchLines_ProductUnitId");
        builder.HasIndex(l => l.SellingPriceId, "IX_PriceChangeBatchLines_SellingPriceId").HasFilter("\"SellingPriceId\" IS NOT NULL");

        builder.ToTable(t => t.HasCheckConstraint("CK_PriceChangeBatchLines_Status_Valid", PrintCheck.In<PriceChangeLineStatus>("Status")));
    }
}

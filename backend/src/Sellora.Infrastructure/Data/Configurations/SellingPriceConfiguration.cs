using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

public class SellingPriceConfiguration : IEntityTypeConfiguration<SellingPrice>
{
    public void Configure(EntityTypeBuilder<SellingPrice> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Price).HasColumnType("numeric(18,4)");

        // Restrict: price history must never be deleted silently with its product unit.
        builder.HasOne(p => p.ProductUnit).WithMany().HasForeignKey(p => p.ProductUnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.CreatedByUser).WithMany().HasForeignKey(p => p.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.ProductUnitId, p.EffectiveFrom });

        // R3b: level and branch scope. The default backfills every existing row as a company Retail price.
        builder.Property(p => p.PriceLevel).HasConversion<string>().HasMaxLength(16).HasDefaultValue(PriceLevel.Retail);
        // Simple FK (R3b-DQ3): the service checks that the branch belongs to the product's company.
        builder.HasOne<Branch>().WithMany().HasForeignKey(p => p.BranchId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SellingPrices_Branches_BranchId");
        builder.HasIndex(p => p.BranchId, "IX_SellingPrices_BranchId").HasFilter("\"BranchId\" IS NOT NULL");
        // One open price per (unit, level) for the company and per (unit, level, branch) for a branch.
        builder.HasIndex(p => new { p.ProductUnitId, p.PriceLevel }, "UX_SellingPrices_Open_Company").IsUnique()
            .HasFilter("\"EffectiveTo\" IS NULL AND \"BranchId\" IS NULL");
        builder.HasIndex(p => new { p.ProductUnitId, p.PriceLevel, p.BranchId }, "UX_SellingPrices_Open_Branch").IsUnique()
            .HasFilter("\"EffectiveTo\" IS NULL AND \"BranchId\" IS NOT NULL");

        // R3c: provenance of a price. NULL ChangeSource = a manual price from before R3c; the history report reads these rows (old price = the previous row).
        builder.Property(p => p.ChangeSource).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<PriceChangeBatch>().WithMany().HasForeignKey(p => p.PriceChangeBatchId).IsRequired(false).OnDelete(DeleteBehavior.SetNull)
            .HasConstraintName("FK_SellingPrices_PriceChangeBatches_PriceChangeBatchId");
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.ClosedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SellingPrices_Users_ClosedByUserId");
        builder.HasIndex(p => p.EffectiveFrom, "IX_SellingPrices_EffectiveFrom");
        builder.HasIndex(p => p.EffectiveTo, "IX_SellingPrices_EffectiveTo").HasFilter("\"EffectiveTo\" IS NOT NULL");
        builder.HasIndex(p => p.PriceChangeBatchId, "IX_SellingPrices_PriceChangeBatchId").HasFilter("\"PriceChangeBatchId\" IS NOT NULL");
        builder.HasIndex(p => p.ClosedByUserId, "IX_SellingPrices_ClosedByUserId").HasFilter("\"ClosedByUserId\" IS NOT NULL");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SellingPrices_ChangeSource_Valid", PrintCheck.In<PriceChangeSource>("ChangeSource", nullable: true));
            t.HasCheckConstraint("CK_SellingPrices_PriceLevel_Valid", PrintCheck.In<PriceLevel>("PriceLevel"));
            t.HasCheckConstraint("CK_SellingPrices_Price_NonNegative", "\"Price\" >= 0");
        });
    }
}

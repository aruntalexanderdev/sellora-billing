using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

/// <summary>R3b: per-company display names of the three fixed price levels. Nothing references the table; the CHECKs on the level columns fix the set.</summary>
public class PriceLevelLabelConfiguration : IEntityTypeConfiguration<PriceLevelLabel>
{
    public void Configure(EntityTypeBuilder<PriceLevelLabel> builder)
    {
        builder.ToTable("PriceLevels");
        builder.HasKey(l => new { l.CompanyId, l.Code });
        builder.Property(l => l.Code).HasConversion<string>().HasMaxLength(16);
        builder.Property(l => l.Name).HasMaxLength(50).IsRequired();
        builder.ToTable(t => t.HasCheckConstraint("CK_PriceLevels_Code_Valid", PrintCheck.In<PriceLevel>("Code")));
    }
}

/// <summary>R3b: per-branch reorder level of a product (NULL inherits the product level, 0 = no alert).</summary>
public class ProductBranchSettingConfiguration : IEntityTypeConfiguration<ProductBranchSetting>
{
    public void Configure(EntityTypeBuilder<ProductBranchSetting> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.ReorderLevel).HasColumnType("numeric(18,3)"); // same precision as Products.ReorderLevel

        builder.HasOne(s => s.Product).WithMany().HasForeignKey(s => s.ProductId).OnDelete(DeleteBehavior.Restrict);
        // Same-company branch: (CompanyId, BranchId) -> Branches (CompanyId, Id). Navigation-less.
        builder.HasOne<Branch>().WithMany().HasForeignKey(s => new { s.CompanyId, s.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_ProductBranchSettings_Branches_CompanyId_BranchId");
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UpdatedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_ProductBranchSettings_Users_UpdatedByUserId");
        builder.HasIndex(s => s.UpdatedByUserId, "IX_ProductBranchSettings_UpdatedByUserId");

        builder.HasIndex(s => new { s.CompanyId, s.ProductId, s.BranchId }, "UX_ProductBranchSettings_Company_Product_Branch").IsUnique();
        builder.HasIndex(s => new { s.CompanyId, s.BranchId }, "IX_ProductBranchSettings_CompanyId_BranchId");
        builder.ToTable(t => t.HasCheckConstraint("CK_ProductBranchSettings_ReorderLevel_NonNegative", "\"ReorderLevel\" IS NULL OR \"ReorderLevel\" >= 0"));
    }
}

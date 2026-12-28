using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

// R5a offers (docs/features/r5a-offers.md, "Database design"). The company FK of Offers and all query filters come from SelloraDbContext.
public class OfferConfiguration : IEntityTypeConfiguration<Offer>
{
    public void Configure(EntityTypeBuilder<Offer> builder)
    {
        builder.HasKey(o => o.Id);
        // Target of the same-company FK from SalesInvoices.
        builder.HasAlternateKey(o => new { o.CompanyId, o.Id });
        builder.Property(o => o.Version).IsRowVersion();

        builder.Property(o => o.Name).HasMaxLength(80).IsRequired();
        builder.Property(o => o.Description).HasMaxLength(300);
        builder.Property(o => o.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(o => o.Value).HasColumnType("numeric(18,4)");
        builder.Property(o => o.MaxDiscount).HasColumnType("numeric(18,4)");
        builder.Property(o => o.MinBillAmount).HasColumnType("numeric(18,4)");
        // Branch wall-clock time, not an instant (BR5).
        builder.Property(o => o.StartsAt).HasColumnType("timestamp without time zone");
        builder.Property(o => o.EndsAt).HasColumnType("timestamp without time zone");
        builder.Property(o => o.Weekdays).HasDefaultValue((short)127);
        builder.Property(o => o.AllowBelowCost).HasDefaultValue(false);
        builder.Property(o => o.PausedByCompany).HasDefaultValue(false);
        builder.Property(o => o.RejectionReason).HasMaxLength(200);

        // Same-company owner branch.
        builder.HasOne<Branch>().WithMany().HasForeignKey(o => new { o.CompanyId, o.BranchId }).HasPrincipalKey(b => new { b.CompanyId, b.Id })
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Offers_Branches_CompanyId_BranchId");
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.SubmittedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Offers_Users_SubmittedByUserId");
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.DecidedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Offers_Users_DecidedByUserId");
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.CreatedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Offers_Users_CreatedByUserId");
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Offers_Users_UpdatedByUserId");

        builder.HasIndex(o => new { o.CompanyId, o.BranchId }, "IX_Offers_CompanyId_BranchId");
        // The till reads only approved offers that have not ended.
        builder.HasIndex(o => new { o.CompanyId, o.EndsAt }, "IX_Offers_Live").HasFilter("\"Status\" = 'Approved'");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Offers_Kind_Valid", PrintCheck.In<OfferKind>("Kind"));
            t.HasCheckConstraint("CK_Offers_Status_Valid", PrintCheck.In<OfferStatus>("Status"));
            t.HasCheckConstraint("CK_Offers_Name_NotBlank", "btrim(\"Name\") <> ''");
            t.HasCheckConstraint("CK_Offers_Value_Range", $"\"Value\" > 0 AND ({OfferCheck.IsAmount} OR \"Value\" <= 100)");
            t.HasCheckConstraint("CK_Offers_MaxDiscount_PercentOnly", $"\"MaxDiscount\" IS NULL OR (\"MaxDiscount\" > 0 AND NOT ({OfferCheck.IsAmount}))");
            t.HasCheckConstraint("CK_Offers_MinBillAmount_BillOnly", "(\"MinBillAmount\" IS NOT NULL) = (\"Kind\" IN ('BillPercent', 'BillAmount')) AND (\"MinBillAmount\" IS NULL OR \"MinBillAmount\" > 0)");
            t.HasCheckConstraint("CK_Offers_Period", "\"EndsAt\" > \"StartsAt\"");
            t.HasCheckConstraint("CK_Offers_Weekdays_Range", "\"Weekdays\" BETWEEN 1 AND 127");
            t.HasCheckConstraint("CK_Offers_Window_Pair", "(\"WindowStart\" IS NULL) = (\"WindowEnd\" IS NULL) AND (\"WindowStart\" IS NULL OR \"WindowStart\" <> \"WindowEnd\")");
            // R5a-D5, BR6, BR7: only a company offer reaches other branches or goes below cost; only a branch offer is decided by someone else.
            t.HasCheckConstraint("CK_Offers_BranchOffer_Limits", "\"BranchId\" IS NULL OR (NOT \"AllBranches\" AND NOT \"AllowBelowCost\")");
            t.HasCheckConstraint("CK_Offers_CompanyOffer_NoApproval", "\"BranchId\" IS NOT NULL OR \"Status\" NOT IN ('Pending', 'Rejected')");
            t.HasCheckConstraint("CK_Offers_Rejected_HasReason", "\"Status\" <> 'Rejected' OR btrim(COALESCE(\"RejectionReason\", '')) <> ''");
            t.HasCheckConstraint("CK_Offers_PausedByCompany_WhenPaused", "NOT \"PausedByCompany\" OR \"Status\" = 'Paused'");
            t.HasCheckConstraint("CK_Offers_Submitted_Pair", "(\"SubmittedAt\" IS NULL) = (\"SubmittedByUserId\" IS NULL)");
            t.HasCheckConstraint("CK_Offers_Decided_Pair", "(\"DecidedAt\" IS NULL) = (\"DecidedByUserId\" IS NULL)");
        });
    }
}

public class OfferTargetConfiguration : IEntityTypeConfiguration<OfferTarget>
{
    public void Configure(EntityTypeBuilder<OfferTarget> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.TargetType).HasConversion<string>().HasMaxLength(20);

        builder.HasOne(t => t.Offer).WithMany(o => o.Targets).HasForeignKey(t => t.OfferId).OnDelete(DeleteBehavior.Cascade);
        // Simple FKs: the service checks that every master belongs to the offer's company, and V__offers-validation.sql re-checks it.
        builder.HasOne<Product>().WithMany().HasForeignKey(t => t.ProductId).IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_OfferTargets_Products_ProductId");
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(t => new { t.ProductId, t.ProductUnitId }).HasPrincipalKey(u => new { u.ProductId, u.Id })
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_OfferTargets_ProductUnits_ProductId_ProductUnitId");
        builder.HasOne<ProductCategory>().WithMany().HasForeignKey(t => t.CategoryId).IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_OfferTargets_ProductCategories_CategoryId");
        builder.HasOne<ProductSubcategory>().WithMany().HasForeignKey(t => t.SubcategoryId).IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_OfferTargets_ProductSubcategories_SubcategoryId");

        // The same target once per offer (PostgreSQL 15+ NULLS NOT DISTINCT).
        builder.HasIndex(t => new { t.OfferId, t.ProductId, t.ProductUnitId, t.CategoryId, t.SubcategoryId }, "UX_OfferTargets_Offer_Target").IsUnique().AreNullsDistinct(false);
        builder.HasIndex(t => new { t.ProductId, t.ProductUnitId }, "IX_OfferTargets_ProductId_ProductUnitId");
        builder.HasIndex(t => t.CategoryId, "IX_OfferTargets_CategoryId");
        builder.HasIndex(t => t.SubcategoryId, "IX_OfferTargets_SubcategoryId");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_OfferTargets_TargetType_Valid", PrintCheck.In<OfferTargetType>("TargetType"));
            t.HasCheckConstraint("CK_OfferTargets_Ids_MatchType",
                "(\"ProductId\" IS NOT NULL) = (\"TargetType\" = 'Product') AND (\"CategoryId\" IS NOT NULL) = (\"TargetType\" = 'Category') "
                + "AND (\"SubcategoryId\" IS NOT NULL) = (\"TargetType\" = 'Subcategory') AND (\"ProductUnitId\" IS NULL OR \"ProductId\" IS NOT NULL)");
        });
    }
}

public class OfferBranchConfiguration : IEntityTypeConfiguration<OfferBranch>
{
    public void Configure(EntityTypeBuilder<OfferBranch> builder)
    {
        builder.HasKey(b => new { b.OfferId, b.BranchId });
        builder.HasOne(b => b.Offer).WithMany(o => o.Branches).HasForeignKey(b => b.OfferId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Branch>().WithMany().HasForeignKey(b => b.BranchId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_OfferBranches_Branches_BranchId");
    }
}

public class OfferPriceLevelConfiguration : IEntityTypeConfiguration<OfferPriceLevel>
{
    public void Configure(EntityTypeBuilder<OfferPriceLevel> builder)
    {
        builder.HasKey(l => new { l.OfferId, l.PriceLevel });
        builder.Property(l => l.PriceLevel).HasConversion<string>().HasMaxLength(16);
        builder.HasOne(l => l.Offer).WithMany(o => o.PriceLevels).HasForeignKey(l => l.OfferId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable(t => t.HasCheckConstraint("CK_OfferPriceLevels_PriceLevel_Valid", PrintCheck.In<PriceLevel>("PriceLevel")));
    }
}

/// <summary>SQL shared by the offer CHECKs and the invoice snapshot CHECKs.</summary>
internal static class OfferCheck
{
    public const string IsAmount = "\"Kind\" IN ('LineAmount', 'BillAmount')";

    public const string LineAmounts = "\"OfferDiscount\" >= 0 AND \"BillOfferShare\" >= 0";
    public const string LineWithinGross = "\"Discount\" + \"OfferDiscount\" <= \"Qty\" * \"UnitPrice\"";
    public const string LineSnapshot =
        "(\"OfferId\" IS NULL) = (\"OfferName\" IS NULL) AND (\"OfferId\" IS NULL) = (\"OfferKind\" IS NULL) AND (\"OfferId\" IS NULL) = (\"OfferValue\" IS NULL) "
        + "AND (\"OfferKind\" IS NULL OR \"OfferKind\" IN ('LinePercent', 'LineAmount')) AND (\"OfferDiscount\" = 0 OR \"OfferId\" IS NOT NULL)";
    public const string BillSnapshot =
        "(\"BillOfferId\" IS NULL) = (\"BillOfferName\" IS NULL) AND (\"BillOfferId\" IS NULL) = (\"BillOfferKind\" IS NULL) AND (\"BillOfferId\" IS NULL) = (\"BillOfferValue\" IS NULL) "
        + "AND (\"BillOfferId\" IS NULL) = (\"BillOfferMinAmount\" IS NULL) AND (\"BillOfferKind\" IS NULL OR \"BillOfferKind\" IN ('BillPercent', 'BillAmount')) "
        + "AND \"BillOfferAmount\" >= 0 AND (\"BillOfferAmount\" = 0 OR \"BillOfferId\" IS NOT NULL)";
}

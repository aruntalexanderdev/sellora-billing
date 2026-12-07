using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

// GS-D14. CompanyId -> Companies (Restrict) and the "Company" query filter come from SelloraDbContext.ConfigureCompanyOwnership/Filters.
// UpdatedByUserId is a snapshot: deliberately no FK (as PlatformAuditEvents.ActorUserId). FeatureCode is checked against the catalogue in the service layer.
public class CompanyFeatureConfiguration : IEntityTypeConfiguration<CompanyFeature>
{
    public void Configure(EntityTypeBuilder<CompanyFeature> builder)
    {
        builder.HasKey(f => f.Id);
        builder.Property(f => f.FeatureCode).HasMaxLength(64).IsRequired();
        builder.Property(f => f.IsEnabled).HasDefaultValue(false);

        builder.HasIndex(f => new { f.CompanyId, f.FeatureCode }, "IX_CompanyFeatures_CompanyId_FeatureCode").IsUnique();

        builder.ToTable(t => t.HasCheckConstraint("CK_CompanyFeatures_FeatureCode_NotEmpty", "btrim(\"FeatureCode\") <> ''"));
    }
}

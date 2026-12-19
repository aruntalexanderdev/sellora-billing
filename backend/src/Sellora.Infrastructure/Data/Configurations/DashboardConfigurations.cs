using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

/// <summary>R4: per-user, per-company dashboard layout (one jsonb document). The company FK and query filter come from SelloraDbContext.</summary>
public class UserDashboardLayoutConfiguration : IEntityTypeConfiguration<UserDashboardLayout>
{
    public void Configure(EntityTypeBuilder<UserDashboardLayout> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.LayoutJson).HasColumnType("jsonb").IsRequired();
        builder.Property(l => l.Version).HasDefaultValue(1);

        builder.HasOne<User>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_UserDashboardLayouts_Users_UserId");

        builder.HasIndex(l => new { l.CompanyId, l.UserId }, "UX_UserDashboardLayouts_CompanyId_UserId").IsUnique();
        builder.HasIndex(l => l.UserId, "IX_UserDashboardLayouts_UserId");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_UserDashboardLayouts_Version_Positive", "\"Version\" >= 1");
            t.HasCheckConstraint("CK_UserDashboardLayouts_LayoutJson_Shape", "COALESCE(jsonb_typeof(\"LayoutJson\"->'widgets'), '') = 'array'");
            t.HasCheckConstraint("CK_UserDashboardLayouts_LayoutJson_Size", "octet_length(\"LayoutJson\"::text) <= 16384");
        });
    }
}

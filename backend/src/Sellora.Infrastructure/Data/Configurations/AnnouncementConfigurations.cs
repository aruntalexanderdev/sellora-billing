using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

public class AnnouncementConfiguration : IEntityTypeConfiguration<Announcement>
{
    public void Configure(EntityTypeBuilder<Announcement> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Title).HasMaxLength(120).IsRequired();
        builder.Property(a => a.Message).HasMaxLength(1000).IsRequired();
        builder.Property(a => a.Priority).HasMaxLength(10).IsRequired();
        builder.Property(a => a.SenderName).HasMaxLength(200).IsRequired();
        builder.Property(a => a.RecallReason).HasMaxLength(500);
        builder.Property(a => a.RecipientCountAtSend).HasDefaultValue(0);

        // SenderUserId / RecalledByUserId are snapshots: deliberately no FKs (as AuditEvents).
        // The mirrored notification is removed by retention cleanup; the announcement record (and its recall audit trail) stays.
        builder.HasOne<Notification>().WithOne().HasForeignKey<Announcement>(a => a.NotificationId)
            .IsRequired(false).OnDelete(DeleteBehavior.SetNull)
            .HasConstraintName("FK_Announcements_Notifications_NotificationId");
        builder.HasIndex(a => a.NotificationId, "UX_Announcements_NotificationId").IsUnique();
        builder.HasIndex(a => new { a.CompanyId, a.CreatedAt }, "IX_Announcements_CompanyId_CreatedAt").IsDescending(false, true);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Announcements_Priority", "\"Priority\" IN ('Info', 'Warning')");
            t.HasCheckConstraint("CK_Announcements_ExpiresAt", "\"ExpiresAt\" IS NULL OR \"ExpiresAt\" > COALESCE(\"ScheduledAt\", \"CreatedAt\")");
        });
    }
}

public class AnnouncementTargetConfiguration : IEntityTypeConfiguration<AnnouncementTarget>
{
    public void Configure(EntityTypeBuilder<AnnouncementTarget> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Kind).HasMaxLength(10).IsRequired();

        builder.HasOne(t => t.Announcement).WithMany(a => a.Targets)
            .HasForeignKey(t => t.AnnouncementId).OnDelete(DeleteBehavior.Cascade);
        // Same-company branch: (CompanyId, BranchId) -> Branches (CompanyId, Id). Navigation-less (no filtered required navigation).
        builder.HasOne<Branch>().WithMany().HasForeignKey(t => new { t.CompanyId, t.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_AnnouncementTargets_Branches_CompanyId_BranchId");
        builder.HasOne<Role>().WithMany().HasForeignKey(t => t.RoleId)
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_AnnouncementTargets_Roles_RoleId");

        builder.HasIndex(t => t.AnnouncementId, "IX_AnnouncementTargets_AnnouncementId");
        builder.HasIndex(t => new { t.CompanyId, t.BranchId }, "IX_AnnouncementTargets_CompanyId_BranchId");
        builder.HasIndex(t => t.RoleId, "IX_AnnouncementTargets_RoleId");

        builder.ToTable(t => t.HasCheckConstraint("CK_AnnouncementTargets_Kind",
            "(\"Kind\" = 'Branch' AND \"BranchId\" IS NOT NULL AND \"RoleId\" IS NULL) OR (\"Kind\" = 'Role' AND \"RoleId\" IS NOT NULL AND \"BranchId\" IS NULL)"));
    }
}

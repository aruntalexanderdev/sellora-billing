using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Type).HasMaxLength(80).IsRequired();
        builder.Property(n => n.Category).HasMaxLength(20).IsRequired();
        builder.Property(n => n.Kind).HasMaxLength(10).IsRequired();
        builder.Property(n => n.Priority).HasMaxLength(10).IsRequired();
        builder.Property(n => n.ActorName).HasMaxLength(200);
        builder.Property(n => n.ActorBranchName).HasMaxLength(200);
        builder.Property(n => n.ExcludedUserIds).HasColumnType("uuid[]").HasDefaultValueSql("'{}'").IsRequired();
        builder.Property(n => n.RelatedBranchIds).HasColumnType("uuid[]").HasDefaultValueSql("'{}'").IsRequired();
        builder.Property(n => n.DocumentType).HasMaxLength(40);
        builder.Property(n => n.DocumentNo).HasMaxLength(50);
        builder.Property(n => n.SubjectType).HasMaxLength(40);
        builder.Property(n => n.ActionType).HasMaxLength(60);
        builder.Property(n => n.IsOpen).HasDefaultValue(false);
        builder.Property(n => n.Payload).HasColumnType("jsonb").IsRequired();
        builder.Property(n => n.PayloadVersion).HasDefaultValue((short)1);
        builder.Property(n => n.DedupKey).HasMaxLength(200);

        // ActorUserId / ClosedByUserId / BranchId / SubjectId are snapshots: deliberately no FKs (as AuditEvents).

        builder.HasIndex(n => new { n.CompanyId, n.ActionType, n.SubjectId }, "UX_Notifications_OpenAction")
            .IsUnique().HasFilter("\"IsOpen\"");
        builder.HasIndex(n => new { n.CompanyId, n.DedupKey }, "UX_Notifications_DedupKey")
            .IsUnique().HasFilter("\"DedupKey\" IS NOT NULL");
        builder.HasIndex(n => new { n.CompanyId, n.PublishedAt }, "IX_Notifications_CompanyId_PublishedAt")
            .IsDescending(false, true);
        builder.HasIndex(n => new { n.CompanyId, n.ActionType }, "IX_Notifications_Open")
            .HasFilter("\"IsOpen\"");
        builder.HasIndex(n => new { n.CompanyId, n.DocumentType, n.DocumentId }, "IX_Notifications_Document");
        builder.HasIndex(n => n.PublishedAt, "IX_Notifications_Cleanup")
            .HasFilter("NOT \"IsOpen\"");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Notifications_Category", "\"Category\" IN ('Stock', 'Purchase', 'Masters', 'Announcements', 'Administration')");
            t.HasCheckConstraint("CK_Notifications_Kind", "\"Kind\" IN ('Action', 'Info')");
            t.HasCheckConstraint("CK_Notifications_Priority", "\"Priority\" IN ('Action', 'Warning', 'Info')");
            t.HasCheckConstraint("CK_Notifications_ActionType_Kind", "(\"Kind\" = 'Action') = (\"ActionType\" IS NOT NULL)");
            t.HasCheckConstraint("CK_Notifications_IsOpen_Kind", "NOT \"IsOpen\" OR \"Kind\" = 'Action'");
        });
    }
}

public class NotificationAudienceConfiguration : IEntityTypeConfiguration<NotificationAudience>
{
    public void Configure(EntityTypeBuilder<NotificationAudience> builder)
    {
        builder.HasKey(a => new { a.NotificationId, a.AudienceKey });
        builder.Property(a => a.AudienceKey).HasMaxLength(120).IsRequired();
        builder.Property(a => a.PermissionCode).HasMaxLength(60);

        builder.HasOne(a => a.Notification).WithMany(n => n.Audiences)
            .HasForeignKey(a => a.NotificationId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(a => new { a.CompanyId, a.AudienceKey, a.PublishedAt }, "IX_NotificationAudiences_Key")
            .IsDescending(false, false, true).IncludeProperties(a => a.NotificationId);
        builder.HasIndex(a => new { a.CompanyId, a.PermissionCode, a.PublishedAt }, "IX_NotificationAudiences_Code")
            .IsDescending(false, false, true).IncludeProperties(a => a.NotificationId);
    }
}

public class NotificationReadConfiguration : IEntityTypeConfiguration<NotificationRead>
{
    public void Configure(EntityTypeBuilder<NotificationRead> builder)
    {
        builder.HasKey(r => new { r.UserId, r.NotificationId });

        builder.HasOne(r => r.Notification).WithMany()
            .HasForeignKey(r => r.NotificationId).OnDelete(DeleteBehavior.Cascade);

        // PK leads with UserId; this serves the cascade delete and per-notification lookups.
        builder.HasIndex(r => r.NotificationId, "IX_NotificationReads_NotificationId");
    }
}

public class NotificationReadStateConfiguration : IEntityTypeConfiguration<NotificationReadState>
{
    public void Configure(EntityTypeBuilder<NotificationReadState> builder)
    {
        builder.HasKey(s => new { s.CompanyId, s.UserId });
    }
}

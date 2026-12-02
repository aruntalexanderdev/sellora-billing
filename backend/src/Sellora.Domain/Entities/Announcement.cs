using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// A company announcement composed by a holder of <c>Notifications.Announce</c> (notifications spec N3, NT-D30). Plain text, no edit (NT-D53): recall and resend.
/// When sent (or released at its scheduled time) it is mirrored into one <see cref="Notification"/> (category Announcements), linked by <see cref="NotificationId"/>.
/// </summary>
public class Announcement : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>The mirrored notification; null until it is created, or after cleanup removed it (FK ON DELETE SET NULL).</summary>
    public Guid? NotificationId { get; set; }

    /// <summary>Max 120 characters (NT-D39).</summary>
    public required string Title { get; set; }
    /// <summary>Plain text, max 1,000 characters (NT-D39).</summary>
    public required string Message { get; set; }
    /// <summary>See <see cref="AnnouncementPriorities"/> (NT-D46).</summary>
    public required string Priority { get; set; }

    /// <summary>Snapshot, no FK (like <see cref="AuditEvent"/>).</summary>
    public Guid SenderUserId { get; set; }
    public required string SenderName { get; set; }

    /// <summary>Null = visible immediately.</summary>
    public DateTimeOffset? ScheduledAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? RecalledAt { get; set; }
    public Guid? RecalledByUserId { get; set; }
    public string? RecallReason { get; set; }

    /// <summary>Set once the real-time signal / push went out (N4 releases scheduled announcements).</summary>
    public DateTimeOffset? SignalSentAt { get; set; }
    public int RecipientCountAtSend { get; set; }

    public List<AnnouncementTarget> Targets { get; set; } = [];
}

/// <summary>Targeting of an announcement: branches only, roles only, or both (role x branch pairs). No rows = not allowed (sending to nobody is blocked, NT-D41).</summary>
public class AnnouncementTarget : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid AnnouncementId { get; set; }
    /// <summary>See <see cref="AnnouncementTargetKinds"/>; matches the set column.</summary>
    public required string Kind { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? RoleId { get; set; }

    public Announcement Announcement { get; set; } = null!;
}

public static class AnnouncementPriorities
{
    public const string Info = "Info";
    public const string Warning = "Warning";
}

public static class AnnouncementTargetKinds
{
    public const string Branch = "Branch";
    public const string Role = "Role";
}

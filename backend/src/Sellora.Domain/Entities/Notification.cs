using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// One row per business event (notifications spec NT-D3). Visibility is evaluated at read time against the audience rows;
/// there are no per-user copies. Written in the same transaction as the business change (NT-D16).
/// </summary>
public class Notification : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>Event type, e.g. <c>transfer.requested</c>. A string (not an enum) so new types need no CHECK change.</summary>
    public required string Type { get; set; }
    /// <summary>See <see cref="NotificationCategories"/>.</summary>
    public required string Category { get; set; }
    /// <summary>See <see cref="NotificationKinds"/>.</summary>
    public required string Kind { get; set; }
    /// <summary>See <see cref="NotificationPriorities"/>.</summary>
    public required string Priority { get; set; }

    /// <summary>Snapshot, no FK (like <see cref="AuditEvent"/>); null = system/job.</summary>
    public Guid? ActorUserId { get; set; }
    public string? ActorName { get; set; }
    public string? ActorBranchName { get; set; }

    /// <summary>Users who never see this item (the actor is implied), e.g. maker-checker exclusions.</summary>
    public Guid[] ExcludedUserIds { get; set; } = [];

    /// <summary>Branch used for the label and deep link.</summary>
    public Guid? BranchId { get; set; }
    public Guid[] RelatedBranchIds { get; set; } = [];

    public string? DocumentType { get; set; }
    public string? DocumentNo { get; set; }
    public Guid? DocumentId { get; set; }

    public string? SubjectType { get; set; }
    public Guid? SubjectId { get; set; }

    /// <summary>Set exactly when <see cref="Kind"/> is Action.</summary>
    public string? ActionType { get; set; }
    public bool IsOpen { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedByUserId { get; set; }

    /// <summary>JSON document (jsonb) of structured parameters.</summary>
    public required string Payload { get; set; }
    public short PayloadVersion { get; set; } = 1;

    /// <summary>Once-per-subject transitions: <c>{Type}:{SubjectId}</c>.</summary>
    public string? DedupKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>= CreatedAt, or the scheduled time for announcements. Used for ordering, since-access and retention.</summary>
    public DateTimeOffset PublishedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public List<NotificationAudience> Audiences { get; set; } = [];
}

public static class NotificationKinds
{
    public const string Action = "Action";
    public const string Info = "Info";
}

public static class NotificationPriorities
{
    public const string Action = "Action";
    public const string Warning = "Warning";
    public const string Info = "Info";
}

public static class NotificationCategories
{
    public const string Stock = "Stock";
    public const string Purchase = "Purchase";
    public const string Masters = "Masters";
    public const string Announcements = "Announcements";
    public const string Administration = "Administration";
}

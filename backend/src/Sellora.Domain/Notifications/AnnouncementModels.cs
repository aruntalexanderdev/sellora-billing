namespace Sellora.Domain.Notifications;

/// <summary>Status of an announcement, computed at read time (never stored): Recalled beats Expired beats Scheduled.</summary>
public static class AnnouncementStatuses
{
    public const string Scheduled = "Scheduled";
    public const string Active = "Active";
    public const string Expired = "Expired";
    public const string Recalled = "Recalled";
}

/// <summary>Create request. <see cref="IdempotencyKey"/> is the optional <c>Idempotency-Key</c> header.</summary>
public sealed record CreateAnnouncementInput(
    string? Title, string? Message, string? Priority,
    IReadOnlyList<Guid>? BranchIds, IReadOnlyList<Guid>? RoleIds,
    DateTimeOffset? ScheduledAt, DateTimeOffset? ExpiresAt,
    string? IdempotencyKey = null, string? CorrelationId = null)
{
    /// <summary>AI assist D16: title and/or message came from an accepted AI suggestion (audit marker only).</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

public sealed record AnnouncementItem(
    Guid Id, string Title, string Message, string Priority, string SenderName,
    IReadOnlyList<Guid> BranchIds, IReadOnlyList<Guid> RoleIds,
    DateTimeOffset? ScheduledAt, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt,
    DateTimeOffset? RecalledAt, int RecipientCountAtSend, string Status);

public sealed record AnnouncementPage(IReadOnlyList<AnnouncementItem> Items, int Total, int Page, int PageSize);

public enum AnnouncementRecallStatus { Recalled, NotFound, Forbidden }

public sealed record AnnouncementRecallResult(AnnouncementRecallStatus Status, AnnouncementItem? Item);

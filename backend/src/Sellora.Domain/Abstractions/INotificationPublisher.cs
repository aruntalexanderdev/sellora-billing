namespace Sellora.Domain.Abstractions;

/// <summary>
/// Stages notification rows in the caller's unit of work (notifications spec, "Write side"): like <c>AuditLog.Append</c> it never calls
/// SaveChanges, so the notification is committed or rolled back with the business change (NT-D16). A no-op when the scope has no membership
/// (seeder, startup migrations, jobs, platform reset - AC20).
/// </summary>
public interface INotificationPublisher
{
    /// <summary>Stages the notification and its audience rows. Skips silently when an open action for the same subject or the same <see cref="NotificationEvent.DedupKey"/> already exists.</summary>
    Task PublishAsync(NotificationEvent e, CancellationToken ct = default);

    /// <summary>Closes (tracked updates, no SaveChanges) the open Action items of <paramref name="subjectId"/> with one of <paramref name="actionTypes"/> for everyone (NT-D10).</summary>
    Task CloseActionsAsync(Guid subjectId, IReadOnlyCollection<string> actionTypes, CancellationToken ct = default);
}

/// <summary>The document a notification links to and groups by (<c>DocumentType:DocumentId</c>, BR12).</summary>
public sealed record NotificationDocument(string Type, Guid Id, string? No);

/// <summary>
/// One business event. <see cref="RequiredPermissions"/> are any-of; <see cref="AudienceBranches"/> lists the branches that qualify (a null entry = the
/// company-level endpoint, reaching company-wide holders only); <see cref="AnyHolder"/> additionally lets every holder of a code at any branch see it
/// (master events without a branch, NT-D47). <see cref="Payload"/> is serialised as structured parameters; the frontend renders the text (NT-D15).
/// </summary>
public sealed record NotificationEvent
{
    /// <summary>Preassigned notification id (announcements link their record to it); null = generated.</summary>
    public Guid? Id { get; init; }
    public required string Type { get; init; }
    public required string Category { get; init; }
    public required string Kind { get; init; }
    public required string Priority { get; init; }
    /// <summary>May be empty when <see cref="AudienceKeys"/> is given.</summary>
    public IReadOnlyList<string> RequiredPermissions { get; init; } = [];
    /// <summary>Explicit audience keys (announcements: <c>a:branch:B</c>, <c>a:role:R</c>, <c>a:role:R:b:B</c>). When set, they replace the permission x branch keys and carry no permission code.</summary>
    public IReadOnlyList<string> AudienceKeys { get; init; } = [];
    /// <summary>When the item becomes visible (scheduled announcements); null = now.</summary>
    public DateTimeOffset? PublishedAt { get; init; }
    /// <summary>When the item stops being visible; null = never.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
    /// <summary>Qualifying branches; a null entry is the company-level endpoint. Empty with <see cref="AnyHolder"/> = master event.</summary>
    public IReadOnlyList<Guid?> AudienceBranches { get; init; } = [];
    public bool AnyHolder { get; init; }
    /// <summary>Branch used for the label and deep link ("where you act").</summary>
    public Guid? LabelBranchId { get; init; }
    public NotificationDocument? Document { get; init; }
    public string? SubjectType { get; init; }
    public Guid? SubjectId { get; init; }
    /// <summary>Required (with <see cref="SubjectId"/>) for Kind Action.</summary>
    public string? ActionType { get; init; }
    public object? Payload { get; init; }
    /// <summary>Besides the actor: maker-checker / level-1 approver exclusions (FI-D46, FI-D51).</summary>
    public IReadOnlyCollection<Guid> ExcludedUserIds { get; init; } = [];
    /// <summary>Once-per-subject transitions: <c>{Type}:{SubjectId}</c>.</summary>
    public string? DedupKey { get; init; }
}

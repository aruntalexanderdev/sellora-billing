using Sellora.Domain.Notifications;

namespace Sellora.Domain.Abstractions;

/// <summary>Read side of the bell (notifications spec, API contract): the single-statement visibility predicate, per-user read state, pending actions and deep-link checks. The caller is the current membership.</summary>
public interface INotificationService
{
    /// <summary>Unread items of the bell, Action-needed first. <paramref name="tab"/>: all, action, stock, purchase, masters, announcements. Bad tab or pageSize throws <see cref="DomainValidationException"/>.</summary>
    Task<NotificationPage> ListAsync(string? tab, int page, int pageSize, CancellationToken ct = default);

    /// <summary>One visible notification (read or not), or null when it is not visible to the caller.</summary>
    Task<NotificationItem?> GetAsync(Guid id, CancellationToken ct = default);

    Task<NotificationCounts> UnreadCountAsync(CancellationToken ct = default);

    /// <summary>Idempotent; false when the notification is not visible to the caller.</summary>
    Task<bool> MarkReadAsync(Guid id, CancellationToken ct = default);

    /// <summary>At most 200 ids; ids the caller cannot see are ignored.</summary>
    Task MarkReadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>Moves the caller's read-all watermark to <paramref name="upTo"/> (capped at now; null = now). Never moves backwards.</summary>
    Task ReadAllAsync(DateTimeOffset? upTo, CancellationToken ct = default);

    /// <summary>Open Action items visible to the caller grouped by action type, regardless of read state (NT-D45).</summary>
    Task<PendingActionsResult> GetPendingActionsAsync(CancellationToken ct = default);

    /// <summary>Deep-link check (BR17); null when the notification itself is not visible.</summary>
    Task<NotificationTarget?> CheckTargetAsync(Guid id, CancellationToken ct = default);
}

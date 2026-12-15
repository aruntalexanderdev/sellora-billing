using Sellora.Domain.Notifications;

namespace Sellora.Domain.Abstractions;

/// <summary>
/// Manual announcements (notifications spec N3, NT-D30). The caller is the current membership (holder of <c>Notifications.Announce</c>, enforced by the
/// controller policy). Validation failures throw <see cref="DomainValidationException"/> with the request field (<c>title</c>, <c>message</c>, <c>priority</c>,
/// <c>branchIds</c>, <c>roleIds</c>, <c>scheduledAt</c>, <c>expiresAt</c>, <c>recipients</c>, <c>reason</c>).
/// </summary>
public interface IAnnouncementService
{
    /// <summary>The caller's own announcements, newest first; an Administrator sees every announcement of the company.</summary>
    Task<AnnouncementPage> ListAsync(int page, int pageSize, CancellationToken ct = default);

    /// <summary>One announcement the caller may see (own, or any for an Administrator); null otherwise.</summary>
    Task<AnnouncementItem?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>How many users (sender excluded) the targets reach right now. Same target validation and audience rules as <see cref="CreateAsync"/>; no targets = 0.</summary>
    Task<int> PreviewAsync(IReadOnlyList<Guid>? branchIds, IReadOnlyList<Guid>? roleIds, CancellationToken ct = default);

    /// <summary>Validates, refuses 0 recipients, stores the announcement and mirrors it into one Notification. Idempotent per key.</summary>
    Task<AnnouncementItem> CreateAsync(CreateAnnouncementInput input, CancellationToken ct = default);

    /// <summary>Sender or Administrator only; reason required. Removes it for everyone (Notification.RevokedAt) and audits <c>announcement.recalled</c>. Idempotent.</summary>
    Task<AnnouncementRecallResult> RecallAsync(Guid id, string? reason, string? correlationId = null, IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? aiAssistedFields = null, CancellationToken ct = default);
}

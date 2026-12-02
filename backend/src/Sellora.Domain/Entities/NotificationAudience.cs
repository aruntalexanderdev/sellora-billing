using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// Who may see a notification: one row per (audience key, notification). Keys are <c>p:{Code}:b:{BranchId}</c>,
/// <c>p:{Code}:company</c>, <c>p:{Code}:any</c>, <c>a:branch:{B}</c>, <c>a:role:{R}</c>, <c>a:role:{R}:b:{B}</c>.
/// </summary>
public class NotificationAudience : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid NotificationId { get; set; }
    public required string AudienceKey { get; set; }
    /// <summary>Required permission code (any-of); null for announcement keys.</summary>
    public string? PermissionCode { get; set; }
    /// <summary>Copied from the notification; immutable.</summary>
    public DateTimeOffset PublishedAt { get; set; }

    public Notification Notification { get; set; } = null!;
}

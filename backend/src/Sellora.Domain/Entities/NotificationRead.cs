using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>Per-user read mark for one notification.</summary>
public class NotificationRead : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid UserId { get; set; }
    public Guid NotificationId { get; set; }
    public DateTimeOffset ReadAt { get; set; } = DateTimeOffset.UtcNow;

    public Notification Notification { get; set; } = null!;
}

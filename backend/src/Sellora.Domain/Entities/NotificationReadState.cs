using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>Per-user "read all" watermark (kept out of memberships so it never touches AccessVersion / permission cache).</summary>
public class NotificationReadState : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset ReadAllBefore { get; set; }
}

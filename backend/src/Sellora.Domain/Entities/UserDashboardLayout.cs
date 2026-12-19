using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// R4: a user's saved dashboard layout for one company (one row per company and user). The layout is always read and
/// written as a whole, so it is stored as a single jsonb document. The row is kept when the user's access to the
/// company is removed; "reset to default" deletes it. Company-owned (filtered and stamped automatically).
/// </summary>
public class UserDashboardLayout : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>The owner of the layout. Always the caller; never taken from a request.</summary>
    public Guid UserId { get; set; }

    /// <summary>
    /// jsonb document <c>{"widgets":[{"key":"today-sales","size":"S","settings":null}]}</c>. Array order is display order.
    /// Entries for hidden or no-longer-permitted widgets are kept. Max 16384 bytes (CHECK constraint).
    /// </summary>
    public string LayoutJson { get; set; } = "{\"widgets\":[]}";

    /// <summary>Version of the layout document schema. Not a concurrency token. Must be at least 1.</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

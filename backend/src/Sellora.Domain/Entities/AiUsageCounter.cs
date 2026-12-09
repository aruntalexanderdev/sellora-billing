using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// Monthly AI usage per company (counts only, no text, no user). Composite key (CompanyId, PeriodMonth); the month is UTC and
/// <see cref="PeriodMonth"/> is its first day. Incremented by raw SQL (atomic cap check), so it has no Id.
/// </summary>
public class AiUsageCounter : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public DateOnly PeriodMonth { get; set; }
    public int Requests { get; set; }
    public int FailedRequests { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

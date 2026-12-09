using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;

namespace Sellora.Domain.Entities;

/// <summary>Per-company AI switch and limits. No row means AI is off; the row is created lazily on first save.</summary>
public class CompanyAiSettings : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public bool IsEnabled { get; set; }
    public AiVoiceMode VoiceMode { get; set; } = AiVoiceMode.Off;
    public int? MonthlyRequestCap { get; set; }
    /// <summary>Soft cap (tokens are known only after the call).</summary>
    public long? MonthlyTokenCap { get; set; }
    public string? ConsentNoticeVersion { get; set; }
    public DateTimeOffset? EnabledAt { get; set; }
    public Guid? EnabledByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedByUserId { get; set; }

    /// <summary>Optimistic-concurrency token, mapped to PostgreSQL xmin (no physical column).</summary>
    public uint Version { get; set; }
}

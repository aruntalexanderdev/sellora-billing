using Sellora.Domain.Features;

namespace Sellora.Domain.Abstractions;

/// <summary>
/// Per-company optional features (GS-D12/GS-D14/GS-D15). No row means disabled. Reads are cached per company for 30 s and invalidated on toggle
/// (other instances lag by at most the TTL). A toggle is audited in PlatformAuditEvents in the same transaction.
/// </summary>
public interface ICompanyFeatureService
{
    Task<bool> IsEnabledAsync(Guid companyId, string code, CancellationToken ct = default);

    /// <summary>Codes of the features enabled for the company (sorted, ordinal).</summary>
    Task<IReadOnlyList<string>> GetEnabledAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>The whole catalogue with the company's switches; null when the company does not exist.</summary>
    Task<IReadOnlyList<CompanyFeatureState>?> ListAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Platform toggle. An unchanged value is <see cref="CompanyFeatureOutcome.Unchanged"/> (no write, no audit row).</summary>
    /// <exception cref="DomainValidationException">Unknown <c>code</c>, or a missing / too long <c>reason</c>.</exception>
    Task<CompanyFeatureOutcome> SetAsync(
        Guid companyId, string code, bool enabled, string reason, Guid actorUserId, string? correlationId = null, CancellationToken ct = default);
}

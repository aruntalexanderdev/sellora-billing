using Sellora.Domain.Offers;

namespace Sellora.Domain.Abstractions;

/// <summary>
/// R5a offer lifecycle (BR6-BR12). A company user is one who holds the code company-wide and works in every branch; everyone else acts for a branch.
/// Commands return null when the caller cannot see the offer (404), throw <see cref="OfferForbiddenException"/> when they see it but may not change it (403),
/// <see cref="DomainValidationException"/> for a broken rule or a wrong state (400), and a concurrency exception when <c>version</c> is stale (409).
/// </summary>
public interface IOfferService
{
    Task<OfferPage> ListAsync(OfferQuery query, CancellationToken ct = default);
    Task<OfferView?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Always a Draft: a company offer when a company user creates it, else an offer of the working branch.</summary>
    Task<OfferView> CreateAsync(OfferInput input, Guid userId, CancellationToken ct = default);

    /// <summary>New terms on an approved branch offer send it back for approval, unless a company user who may approve made the edit.</summary>
    Task<OfferView?> UpdateAsync(Guid id, OfferInput input, uint version, Guid userId, CancellationToken ct = default);

    /// <summary>Only a draft that was never submitted.</summary>
    Task<bool> DeleteAsync(Guid id, Guid userId, CancellationToken ct = default);

    Task<OfferView?> SubmitAsync(Guid id, uint version, Guid userId, CancellationToken ct = default);
    Task<OfferView?> ApproveAsync(Guid id, uint version, Guid userId, CancellationToken ct = default);
    Task<OfferView?> RejectAsync(Guid id, uint version, string? reason, Guid userId, CancellationToken ct = default);
    Task<OfferView?> PauseAsync(Guid id, uint version, Guid userId, CancellationToken ct = default);
    Task<OfferView?> ResumeAsync(Guid id, uint version, Guid userId, CancellationToken ct = default);
    Task<OfferView?> EndAsync(Guid id, uint version, Guid userId, CancellationToken ct = default);
}

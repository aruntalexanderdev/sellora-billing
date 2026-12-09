using Sellora.Domain.Ai;
using Sellora.Domain.Entities;

namespace Sellora.Domain.Abstractions;

/// <summary>Company-facing AI text assist (BR1-BR10). The browser never calls a provider (D4).</summary>
public interface IAiAssistService
{
    /// <summary>Fails closed: any problem yields <c>TextAssist = false</c> with a reason. <paramref name="userHasAssistPermission"/> is decided by the caller (Ai.Assist).</summary>
    Task<AiCapabilities> GetCapabilitiesAsync(bool userHasAssistPermission, CancellationToken ct = default);

    /// <exception cref="DomainValidationException">Field <c>text</c> or <c>mode</c> invalid.</exception>
    /// <exception cref="AiUnavailableException">503 codes.</exception>
    /// <exception cref="AiQuotaExceededException">Monthly cap reached.</exception>
    Task<AiImproveResult> ImproveAsync(AiImproveInput input, CancellationToken ct = default);
}

/// <summary>Platform-level connection management (D11, D14). The API key is never returned.</summary>
public interface IAiConnectionService
{
    Task<IReadOnlyList<AiProviderConnection>> ListAsync(CancellationToken ct = default);
    Task<AiProviderConnection?> GetAsync(Guid id, CancellationToken ct = default);
    Task<AiProviderConnection> CreateAsync(UpsertAiConnectionInput input, Guid actorUserId, string? correlationId, CancellationToken ct = default);
    /// <summary>Null when the connection does not exist. A stale <c>Version</c> raises DbUpdateConcurrencyException (409).</summary>
    Task<AiProviderConnection?> UpdateAsync(Guid id, UpsertAiConnectionInput input, Guid actorUserId, string? correlationId, CancellationToken ct = default);
    /// <summary>Null when the connection does not exist.</summary>
    Task<AiConnectionTestResult?> TestAsync(Guid id, Guid actorUserId, string? correlationId, CancellationToken ct = default);
    AiPlatformStatus GetStatus();
}

/// <summary>Per-company AI switch, consent and caps (BR9, BR10, D12, D14).</summary>
public interface IAiSettingsService
{
    Task<AiSettingsView> GetAsync(CancellationToken ct = default);
    /// <exception cref="DomainValidationException">Fields <c>consentAccepted</c>, <c>voiceMode</c>, caps.</exception>
    Task<AiSettingsView> UpdateAsync(UpdateAiSettingsInput input, Guid actorUserId, string? correlationId, CancellationToken ct = default);
}

/// <summary>Protects provider API keys at rest (Data Protection, purpose <c>Sellora.Ai.ProviderApiKey.v1</c>).</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    /// <summary>False when the payload cannot be decrypted (key ring lost): the caller treats the connection as not configured.</summary>
    bool TryUnprotect(string protectedPayload, out string plaintext);
}

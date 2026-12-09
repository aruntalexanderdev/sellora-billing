using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Ai;

namespace Sellora.Api.Contracts;

// AI assist (docs/features/ai-assist.md, API contract). Enums travel as strings. The API key is never part of any response.

public record AiCapabilitiesDto(
    bool TextAssist, AiVoiceMode VoiceMode, IReadOnlyList<string> Languages, IReadOnlyList<AiAssistMode> Modes, int MaxInputLength, string? UnavailableReason);

/// <summary>Text/Mode are validated by the service (field errors <c>text</c>/<c>mode</c>), so an empty value is a 400 on that field.</summary>
public record ImproveTextRequest(string? Text, AiAssistMode? Mode, [MaxLength(10)] string? SourceLanguage, int? MaxLength);

public record ImproveTextResponse(string Suggestion, bool Changed, IReadOnlyList<string> Warnings, string? DetectedLanguage);

public record AiConnectionDto(
    Guid Id, string Name, AiProviderType ProviderType, AiCapability Capability, string? EndpointUrl, string ModelName,
    bool HasApiKey, string? ApiKeyHint, int TimeoutSeconds, int MaxConcurrentRequests, bool IsEnabled, bool IsDefault,
    DateTimeOffset? LastTestedAt, string? LastTestResult, int? LastLatencyMs, string? LastError, DateTimeOffset? LastErrorAt,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, uint Version);

public record CreateAiConnectionRequest(
    string? Name, AiProviderType ProviderType, AiCapability Capability, string? EndpointUrl, string? ModelName, string? ApiKey,
    int TimeoutSeconds = 15, int MaxConcurrentRequests = 4, bool IsEnabled = false, bool IsDefault = false);

/// <summary>A blank <c>ApiKey</c> keeps the stored key. <c>Version</c> is the value last read (optimistic concurrency, 409 when stale).</summary>
public record UpdateAiConnectionRequest(
    string? Name, AiProviderType ProviderType, AiCapability Capability, string? EndpointUrl, string? ModelName, string? ApiKey,
    int TimeoutSeconds = 15, int MaxConcurrentRequests = 4, bool IsEnabled = false, bool IsDefault = false, uint? Version = null);

public record AiConnectionTestDto(bool Ok, int LatencyMs, string? Error);

public record AiPlatformStatusDto(bool DeploymentEnabled, bool AllowCustomEndpoints, bool KeyRingProtected);

public record AiSettingsDto(
    bool IsEnabled, AiVoiceMode VoiceMode, int? MonthlyRequestCap, long? MonthlyTokenCap, DateTimeOffset? EnabledAt, string? EnabledByName,
    int RequestsThisMonth, bool ProviderConfigured, bool DeploymentEnabled);

public record UpdateAiSettingsRequest(bool IsEnabled, AiVoiceMode VoiceMode, int? MonthlyRequestCap, long? MonthlyTokenCap, bool ConsentAccepted);

/// <summary>Audit marker on a save request (D7): the user accepted an AI suggestion for <see cref="Field"/> ("reason" or "notes"). Carries no text.</summary>
public record AiAssistedFieldRequest(
    [Required, MaxLength(40)] string Field,
    [Required] AiAssistMode? Mode,
    [MaxLength(10)] string? Language);

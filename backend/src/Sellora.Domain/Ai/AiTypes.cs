using Sellora.Domain.Entities;

namespace Sellora.Domain.Ai;

/// <summary>Stable codes returned as <c>extensions.code</c> of ProblemDetails (API contract) and as <c>unavailableReason</c>.</summary>
public static class AiErrorCodes
{
    public const string Disabled = "ai_disabled";
    public const string NotConfigured = "ai_not_configured";
    public const string Busy = "ai_busy";
    public const string Timeout = "ai_timeout";
    public const string ProviderError = "ai_provider_error";
    public const string RateLimited = "ai_rate_limited";
    public const string MonthlyCapReached = "ai_monthly_cap_reached";
}

/// <summary><c>unavailableReason</c> values of the capabilities response.</summary>
public static class AiUnavailableReasons
{
    public const string DeploymentDisabled = "deployment_disabled";
    public const string CompanyDisabled = "company_disabled";
    public const string NotConfigured = "not_configured";
    public const string NoPermission = "no_permission";
    public const string MonthlyCapReached = "monthly_cap_reached";
}

/// <summary>Warning codes on an improve result.</summary>
public static class AiWarnings
{
    public const string NumbersChanged = "numbers_changed";
    public const string ExceedsMaxLength = "exceeds_max_length";
}

/// <summary>AI is switched off, not configured, busy, slow or failing (503). Never carries provider text (BR4).</summary>
public sealed class AiUnavailableException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The company's monthly request/token cap is reached (429).</summary>
public sealed class AiQuotaExceededException() : Exception("The monthly AI limit for this company is reached.")
{
    public string Code => AiErrorCodes.MonthlyCapReached;
}

public sealed record AiImproveInput(string Text, AiAssistMode Mode, string? SourceLanguage = null, int? MaxLength = null);

/// <summary><paramref name="Changed"/> is false when the suggestion equals the input ("No changes suggested").</summary>
public sealed record AiImproveResult(string Suggestion, bool Changed, IReadOnlyList<string> Warnings, string? DetectedLanguage);

public sealed record AiCapabilities(
    bool TextAssist, AiVoiceMode VoiceMode, IReadOnlyList<string> Languages, IReadOnlyList<AiAssistMode> Modes, int MaxInputLength, string? UnavailableReason);

/// <summary>Input of a platform connection save. A blank <see cref="ApiKey"/> on update keeps the stored key.</summary>
public sealed record UpsertAiConnectionInput(
    string Name, AiProviderType ProviderType, AiCapability Capability, string? EndpointUrl, string ModelName, string? ApiKey,
    int TimeoutSeconds, int MaxConcurrentRequests, bool IsEnabled, bool IsDefault, uint? Version = null);

public sealed record AiConnectionTestResult(bool Ok, int LatencyMs, string? Error);

public sealed record AiPlatformStatus(bool DeploymentEnabled, bool AllowCustomEndpoints, bool KeyRingProtected);

/// <summary>Input of the company AI switch (PUT /settings/ai).</summary>
public sealed record UpdateAiSettingsInput(bool IsEnabled, AiVoiceMode VoiceMode, int? MonthlyRequestCap, long? MonthlyTokenCap, bool ConsentAccepted);

public sealed record AiSettingsView(
    bool IsEnabled, AiVoiceMode VoiceMode, int? MonthlyRequestCap, long? MonthlyTokenCap, DateTimeOffset? EnabledAt, Guid? EnabledByUserId,
    int RequestsThisMonth, bool ProviderConfigured, bool DeploymentEnabled);

/// <summary>Audit marker (D7): a save carried a field whose text the user accepted from an AI suggestion. No text.</summary>
public sealed record AiAssistedField(string Field, AiAssistMode Mode, string? Language);

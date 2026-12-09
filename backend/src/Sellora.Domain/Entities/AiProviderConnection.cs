using Sellora.Domain.Ai;

namespace Sellora.Domain.Entities;

/// <summary>
/// A platform-level AI provider connection (D11, D14). Not company-owned. The API key is stored only as a Data Protection
/// payload (<see cref="ApiKeyProtected"/>) and never returned or logged. User ids are snapshots (no FK).
/// </summary>
public class AiProviderConnection
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public AiProviderType ProviderType { get; set; }
    public AiCapability Capability { get; set; }
    public string? EndpointUrl { get; set; }
    /// <summary>Model name; for Azure OpenAI the deployment name.</summary>
    public required string ModelName { get; set; }
    public string? ApiKeyProtected { get; set; }
    public string? ApiKeyHint { get; set; }
    public int TimeoutSeconds { get; set; } = 15;
    /// <summary>Per API instance.</summary>
    public int MaxConcurrentRequests { get; set; } = 4;
    public bool IsEnabled { get; set; }
    public bool IsDefault { get; set; }
    public DateTimeOffset? LastTestedAt { get; set; }
    public string? LastTestResult { get; set; }
    public int? LastLatencyMs { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? LastErrorAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreatedByUserId { get; set; }
    public Guid? UpdatedByUserId { get; set; }

    /// <summary>Optimistic-concurrency token, mapped to PostgreSQL xmin (no physical column).</summary>
    public uint Version { get; set; }
}

namespace Sellora.Infrastructure.Ai;

/// <summary>Configuration section <c>Ai</c> (read through IOptionsMonitor, so the kill switch applies without a restart).</summary>
public sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary>Deployment kill switch.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>OpenAI-compatible connections with a free endpoint URL.</summary>
    public bool AllowCustomEndpoints { get; set; }
    /// <summary>Allows RFC 1918 / CGNAT / ULA addresses for custom endpoints. Loopback, link-local and metadata addresses stay blocked.</summary>
    public bool AllowPrivateNetworkEndpoints { get; set; }
    public int MaxInputLength { get; set; } = 1000;
    public AiRateLimitOptions RateLimit { get; set; } = new();
}

public sealed class AiRateLimitOptions
{
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
}

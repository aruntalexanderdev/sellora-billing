namespace Sellora.Domain.Features;

/// <summary>One catalogue feature with its current switch for one company (platform console).</summary>
public sealed record CompanyFeatureState(
    string Code, string Label, string Description, bool IsEnabled, DateTimeOffset? UpdatedAt, Guid? UpdatedByUserId);

public enum CompanyFeatureOutcome { NotFound, Unchanged, Changed }

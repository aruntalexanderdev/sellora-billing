using System.Text.Json;
using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Dashboard;

/// <summary>One placed widget. <see cref="Settings"/> is reserved (R4-OQ6): null or <c>{}</c> only.</summary>
public sealed record DashboardWidgetPlacement(string Key, string Size, JsonElement? Settings = null);

public sealed record SaveDashboardLayoutInput(int Version, IReadOnlyList<DashboardWidgetPlacement>? Widgets);

/// <summary>The layout the caller may see: <see cref="Widgets"/> and <see cref="Catalogue"/> are already limited to the permitted widgets.</summary>
public sealed record DashboardLayoutResult(
    bool IsDefault, int Version, IReadOnlyList<DashboardWidgetPlacement> Widgets, IReadOnlyList<DashboardWidgetDefinition> Catalogue);

/// <summary>R4: per-user, per-company dashboard layout. The company comes from the scoped company context; the caller supplies the user and the widget keys the user may see.</summary>
public interface IDashboardLayoutService
{
    Task<DashboardLayoutResult> GetAsync(Guid userId, IReadOnlySet<string> permittedKeys, CancellationToken ct = default);

    /// <summary>Validates (<see cref="DomainValidationException"/>), merges hidden entries back in (BR-4), upserts. Last save wins.</summary>
    Task<DashboardLayoutResult> SaveAsync(Guid userId, SaveDashboardLayoutInput input, IReadOnlySet<string> permittedKeys, CancellationToken ct = default);

    /// <summary>Deletes the saved layout; idempotent.</summary>
    Task ResetAsync(Guid userId, CancellationToken ct = default);
}

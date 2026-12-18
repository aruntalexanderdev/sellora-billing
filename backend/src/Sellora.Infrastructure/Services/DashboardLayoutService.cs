using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Dashboard;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>R4 dashboard layout storage: one jsonb row per (company, user). Not audited (BR-13).</summary>
public sealed class DashboardLayoutService(SelloraDbContext db, ILogger<DashboardLayoutService> logger) : IDashboardLayoutService
{
    public async Task<DashboardLayoutResult> GetAsync(Guid userId, IReadOnlySet<string> permittedKeys, CancellationToken ct = default)
    {
        var row = await db.UserDashboardLayouts.AsNoTracking().FirstOrDefaultAsync(l => l.UserId == userId, ct);
        if (row is null) return Result(true, DefaultPlacements(permittedKeys), permittedKeys);

        if (!TryParse(row.LayoutJson, out var stored))
        {
            logger.LogWarning("Dashboard layout {LayoutId} of user {UserId} cannot be parsed; returning the default layout.", row.Id, userId);
            return Result(false, DefaultPlacements(permittedKeys), permittedKeys);
        }
        return Result(false, stored.Where(p => permittedKeys.Contains(p.Key)).ToList(), permittedKeys);
    }

    public async Task<DashboardLayoutResult> SaveAsync(Guid userId, SaveDashboardLayoutInput input, IReadOnlySet<string> permittedKeys, CancellationToken ct = default)
    {
        var widgets = Validate(input, permittedKeys);

        for (var attempt = 1; ; attempt++)
        {
            var row = await db.UserDashboardLayouts.FirstOrDefaultAsync(l => l.UserId == userId, ct);
            var stored = new List<DashboardWidgetPlacement>();
            if (row is not null && !TryParse(row.LayoutJson, out stored)) stored = []; // an unreadable document is replaced

            var merged = Merge(widgets, stored, permittedKeys);
            var json = Serialize(merged);
            var now = DateTimeOffset.UtcNow;
            if (row is null)
                db.UserDashboardLayouts.Add(new UserDashboardLayout { Id = Guid.NewGuid(), UserId = userId, LayoutJson = json, Version = DashboardWidgetCatalog.CurrentVersion, CreatedAt = now, UpdatedAt = now });
            else
            {
                row.LayoutJson = json;
                row.Version = DashboardWidgetCatalog.CurrentVersion;
                row.UpdatedAt = now;
            }

            try
            {
                await db.SaveChangesAsync(ct);
                return Result(false, merged.Where(p => permittedKeys.Contains(p.Key)).ToList(), permittedKeys);
            }
            catch (DbUpdateException ex) when (attempt == 1 && IsUniqueViolation(ex))
            {
                // Two first saves collided on (CompanyId, UserId): reload and update (last save wins).
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task ResetAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.UserDashboardLayouts.Where(l => l.UserId == userId).ToListAsync(ct);
        if (rows.Count == 0) return;
        db.UserDashboardLayouts.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    private static List<DashboardWidgetPlacement> Validate(SaveDashboardLayoutInput input, IReadOnlySet<string> permittedKeys)
    {
        var errors = new List<FieldError>();
        if (input.Version != DashboardWidgetCatalog.CurrentVersion)
            errors.Add(new("version", $"Layout version must be {DashboardWidgetCatalog.CurrentVersion}."));

        var widgets = input.Widgets;
        if (widgets is null) errors.Add(new("widgets", "Widgets are required."));
        else if (widgets.Count > DashboardWidgetCatalog.All.Count)
            errors.Add(new("widgets", $"A layout holds at most {DashboardWidgetCatalog.All.Count} widgets."));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; widgets is not null && i < widgets.Count; i++)
        {
            var w = widgets[i];
            var def = DashboardWidgetCatalog.Find(w?.Key);
            if (def is null) errors.Add(new($"widgets[{i}].key", "Unknown widget."));
            else if (!permittedKeys.Contains(def.Key)) errors.Add(new($"widgets[{i}].key", "You do not have access to this widget."));
            else if (!seen.Add(def.Key)) errors.Add(new($"widgets[{i}].key", "A widget can be added only once."));

            if (def is not null && !def.AllowedSizes.Contains(w!.Size, StringComparer.Ordinal))
                errors.Add(new($"widgets[{i}].size", $"Size must be one of: {string.Join(", ", def.AllowedSizes)}."));
            else if (def is null && w is not null && w.Size is not ("S" or "M" or "L"))
                errors.Add(new($"widgets[{i}].size", "Size must be S, M or L."));

            if (w?.Settings is { } s && s.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                && !(s.ValueKind == JsonValueKind.Object && !s.EnumerateObject().Any()))
                errors.Add(new($"widgets[{i}].settings", "Settings are not supported yet; send null or {}."));
        }

        if (errors.Count > 0) throw new DomainValidationException(errors);
        return widgets!.Select(w => new DashboardWidgetPlacement(w.Key, w.Size, null)).ToList();
    }

    /// <summary>BR-4: stored entries that are known but not permitted now stay, after the nearest stored entry before them that is in the new list (or first).</summary>
    private static List<DashboardWidgetPlacement> Merge(List<DashboardWidgetPlacement> incoming, List<DashboardWidgetPlacement> stored, IReadOnlySet<string> permittedKeys)
    {
        var incomingKeys = incoming.Select(w => w.Key).ToHashSet(StringComparer.Ordinal);
        var leading = new List<DashboardWidgetPlacement>();
        var after = new Dictionary<string, List<DashboardWidgetPlacement>>(StringComparer.Ordinal);
        string? anchor = null;
        foreach (var s in stored)
        {
            if (incomingKeys.Contains(s.Key)) { anchor = s.Key; continue; }
            if (permittedKeys.Contains(s.Key)) continue; // permitted and removed by the user
            if (anchor is null) leading.Add(s);
            else
            {
                if (!after.TryGetValue(anchor, out var list)) after[anchor] = list = [];
                list.Add(s);
            }
        }

        var result = new List<DashboardWidgetPlacement>(leading);
        foreach (var w in incoming)
        {
            result.Add(w);
            if (after.TryGetValue(w.Key, out var hidden)) result.AddRange(hidden);
        }
        return result;
    }

    private static bool TryParse(string json, out List<DashboardWidgetPlacement> placements)
    {
        placements = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("widgets", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in arr.EnumerateArray())
            {
                var key = e.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                var def = DashboardWidgetCatalog.Find(key);
                if (def is null || !seen.Add(def.Key)) continue; // unknown keys are dropped (BR-2)
                var size = e.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.String ? sz.GetString() : null;
                placements.Add(new DashboardWidgetPlacement(def.Key, size is not null && def.AllowedSizes.Contains(size) ? size : def.DefaultSize, null));
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            placements = [];
            return false;
        }
    }

    private static string Serialize(IEnumerable<DashboardWidgetPlacement> placements) =>
        JsonSerializer.Serialize(new { widgets = placements.Select(p => new { key = p.Key, size = p.Size, settings = (object?)null }) });

    private static List<DashboardWidgetPlacement> DefaultPlacements(IReadOnlySet<string> permittedKeys) =>
        DashboardWidgetCatalog.DefaultLayout.Where(w => permittedKeys.Contains(w.Key)).Select(w => new DashboardWidgetPlacement(w.Key, w.DefaultSize, null)).ToList();

    private static DashboardLayoutResult Result(bool isDefault, IReadOnlyList<DashboardWidgetPlacement> widgets, IReadOnlySet<string> permittedKeys) =>
        new(isDefault, DashboardWidgetCatalog.CurrentVersion, widgets, DashboardWidgetCatalog.All.Where(w => permittedKeys.Contains(w.Key)).ToList());

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UX_UserDashboardLayouts_CompanyId_UserId" };
}

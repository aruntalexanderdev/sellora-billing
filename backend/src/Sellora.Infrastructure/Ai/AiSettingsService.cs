using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Ai;

/// <summary>The company's AI switch as read by the capability check (cached 30 s per company, removed on save).</summary>
public sealed record AiCompanySwitch(bool IsEnabled, AiVoiceMode VoiceMode, int? MonthlyRequestCap, long? MonthlyTokenCap)
{
    public static readonly AiCompanySwitch Off = new(false, AiVoiceMode.Off, null, null);
    public static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
    public static string CacheKey(Guid companyId) => $"ai-company-switch:{companyId:N}";

    public static async Task<AiCompanySwitch> ReadAsync(SelloraDbContext db, IMemoryCache cache, Guid companyId, CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey(companyId), out AiCompanySwitch? hit) && hit is not null) return hit;
        var row = await db.CompanyAiSettings.AsNoTracking().Where(s => s.CompanyId == companyId)
            .Select(s => new AiCompanySwitch(s.IsEnabled, s.VoiceMode, s.MonthlyRequestCap, s.MonthlyTokenCap)).SingleOrDefaultAsync(ct) ?? Off;
        cache.Set(CacheKey(companyId), row, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = CacheTtl });
        return row;
    }
}

/// <summary>
/// Company AI settings (BR9, BR10, D12, D14). The row is created lazily on the first save (no row = off). Switching on needs consent; who and when is
/// stamped and audited as <c>ai.settings_changed</c> (flags only). Release 1 accepts voice mode Off only.
/// </summary>
public sealed class AiSettingsService(
    SelloraDbContext db, IMemoryCache cache, IOptionsMonitor<AiOptions> options, AiUsageMeter meter, TimeProvider clock) : IAiSettingsService
{
    public const string ConsentNoticeVersion = "v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public async Task<AiSettingsView> GetAsync(CancellationToken ct = default)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var row = await db.CompanyAiSettings.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId, ct);
        return await ToViewAsync(row, companyId, ct);
    }

    public async Task<AiSettingsView> UpdateAsync(UpdateAiSettingsInput input, Guid actorUserId, string? correlationId, CancellationToken ct = default)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        if (!Enum.IsDefined(input.VoiceMode)) throw new DomainValidationException("voiceMode", "Choose a valid voice mode.");
        if (input.VoiceMode != AiVoiceMode.Off) throw new DomainValidationException("voiceMode", "Voice input is not available yet.");
        if (input.MonthlyRequestCap is <= 0) throw new DomainValidationException("monthlyRequestCap", "The monthly request limit must be greater than zero, or empty for no limit.");
        if (input.MonthlyTokenCap is <= 0) throw new DomainValidationException("monthlyTokenCap", "The monthly token limit must be greater than zero, or empty for no limit.");

        var row = await db.CompanyAiSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct);
        var wasEnabled = row?.IsEnabled ?? false;
        if (input.IsEnabled && !wasEnabled && !input.ConsentAccepted)
            throw new DomainValidationException("consentAccepted", "Accept the notice that the text is sent to the AI provider to switch AI on.");

        var now = clock.GetUtcNow();
        var before = row is null ? null : Snapshot(row);
        var isNew = row is null;
        if (row is null)
        {
            row = new CompanyAiSettings { Id = Guid.NewGuid(), CompanyId = companyId };
            db.CompanyAiSettings.Add(row);
        }

        row.IsEnabled = input.IsEnabled;
        row.VoiceMode = input.VoiceMode;
        row.MonthlyRequestCap = input.MonthlyRequestCap;
        row.MonthlyTokenCap = input.MonthlyTokenCap;
        if (input.IsEnabled && !wasEnabled)
        {
            row.EnabledAt = now;
            row.EnabledByUserId = actorUserId;
            row.ConsentNoticeVersion = ConsentNoticeVersion;
        }
        var after = Snapshot(row);
        var changed = isNew ? input.IsEnabled || input.MonthlyRequestCap is not null || input.MonthlyTokenCap is not null : before != after;
        if (changed || isNew)
        {
            row.UpdatedAt = now;
            row.UpdatedByUserId = actorUserId;
        }

        if (changed)
        {
            db.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(), CompanyId = companyId, OccurredAt = now, ActorUserId = actorUserId,
                Action = AuditActions.AiSettingsChanged, TargetType = AuditTargets.CompanyAiSettings, TargetId = row.Id,
                Before = before is null ? null : JsonSerializer.Serialize(before, Json),
                After = JsonSerializer.Serialize(after, Json),
                CorrelationId = correlationId is { Length: > 64 } c ? c[..64] : correlationId,
            });
        }

        await db.SaveChangesAsync(ct);
        cache.Remove(AiCompanySwitch.CacheKey(companyId));
        return await ToViewAsync(row, companyId, ct);
    }

    private static AiSettingsSnapshot Snapshot(CompanyAiSettings s) => new(s.IsEnabled, s.VoiceMode, s.MonthlyRequestCap, s.MonthlyTokenCap);

    private sealed record AiSettingsSnapshot(bool IsEnabled, AiVoiceMode VoiceMode, int? MonthlyRequestCap, long? MonthlyTokenCap);

    private async Task<AiSettingsView> ToViewAsync(CompanyAiSettings? row, Guid companyId, CancellationToken ct)
    {
        var (requests, _) = await meter.GetMonthAsync(companyId, ct);
        var configured = await AiConnectionLookup.HasUsableDefaultTextAsync(db, ct);
        return new AiSettingsView(
            row?.IsEnabled ?? false, row?.VoiceMode ?? AiVoiceMode.Off, row?.MonthlyRequestCap, row?.MonthlyTokenCap,
            row?.EnabledAt, row?.EnabledByUserId, requests, configured, options.CurrentValue.Enabled);
    }
}

/// <summary>Shared lookups for the default Text connection.</summary>
internal static class AiConnectionLookup
{
    public static Task<AiProviderConnection?> DefaultTextAsync(SelloraDbContext db, CancellationToken ct) =>
        db.AiProviderConnections.AsNoTracking()
            .Where(c => c.Capability == AiCapability.Text && c.IsEnabled && c.IsDefault)
            .SingleOrDefaultAsync(ct);

    /// <summary>An enabled default Text connection that has a stored key (decryptability is checked when the client is built).</summary>
    public static Task<bool> HasUsableDefaultTextAsync(SelloraDbContext db, CancellationToken ct) =>
        db.AiProviderConnections.AsNoTracking().AnyAsync(
            c => c.Capability == AiCapability.Text && c.IsEnabled && c.IsDefault && c.ApiKeyProtected != null, ct);
}

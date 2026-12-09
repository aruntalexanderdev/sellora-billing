using Microsoft.Extensions.Caching.Memory;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

public class AiSettingsServiceTests
{
    private static UpdateAiSettingsInput On(bool consent = true, int? requests = null, long? tokens = null, AiVoiceMode voice = AiVoiceMode.Off) => new(true, voice, requests, tokens, consent);
    private static UpdateAiSettingsInput Off() => new(false, AiVoiceMode.Off, null, null, false);

    private static Task<List<AuditEvent>> AuditAsync(AiWorld w) =>
        w.Db.AuditEvents.AsNoTracking().Where(e => e.Action == AuditActions.AiSettingsChanged).OrderBy(e => e.OccurredAt).ToListAsync();

    [Fact]
    public async Task Get_NoRow_ReportsOffWithDefaults()
    {
        using var w = new AiWorld();

        var v = await w.Settings().GetAsync();

        Assert.False(v.IsEnabled);
        Assert.Equal(AiVoiceMode.Off, v.VoiceMode);
        Assert.Null(v.EnabledAt);
        Assert.Equal(0, v.RequestsThisMonth);
        Assert.False(v.ProviderConfigured);
        Assert.True(v.DeploymentEnabled);
    }

    [Fact]
    public async Task Update_SwitchOnWithoutConsent_Throws400OnConsentAcceptedAndSavesNothing()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Settings().UpdateAsync(On(consent: false), w.ActorId, null));

        Assert.Equal("consentAccepted", ex.Field);
        Assert.Empty(await w.Db.CompanyAiSettings.ToListAsync());
        Assert.Empty(await AuditAsync(w));
    }

    [Fact]
    public async Task Update_SwitchOnWithConsent_StampsEnabledAtEnabledByAndConsentVersion()
    {
        using var w = new AiWorld();

        var view = await w.Settings().UpdateAsync(On(), w.ActorId, null);

        Assert.True(view.IsEnabled);
        Assert.Equal(AiWorld.Now, view.EnabledAt);
        Assert.Equal(w.ActorId, view.EnabledByUserId);
        var row = await w.Db.CompanyAiSettings.AsNoTracking().SingleAsync();
        Assert.Equal(AiSettingsService.ConsentNoticeVersion, row.ConsentNoticeVersion);
        Assert.Equal(w.CompanyId, row.CompanyId);
    }

    [Fact]
    public async Task Update_ChangingCapsWhileOn_DoesNotRestampEnabledAtOrBy()
    {
        using var w = new AiWorld();
        await w.Settings().UpdateAsync(On(), w.ActorId, null);
        w.Clock.Now = AiWorld.Now.AddDays(3);
        var other = Guid.NewGuid();

        var view = await w.Settings().UpdateAsync(On(consent: false, requests: 100), other, null);

        Assert.Equal(AiWorld.Now, view.EnabledAt);
        Assert.Equal(w.ActorId, view.EnabledByUserId);
        Assert.Equal(100, view.MonthlyRequestCap);
    }

    [Fact]
    public async Task Update_SwitchOffThenOnAgain_RequiresConsentAndRestamps()
    {
        using var w = new AiWorld();
        await w.Settings().UpdateAsync(On(), w.ActorId, null);
        await w.Settings().UpdateAsync(Off(), w.ActorId, null);
        w.Clock.Now = AiWorld.Now.AddDays(1);
        var other = Guid.NewGuid();

        await Assert.ThrowsAsync<DomainValidationException>(() => w.Settings().UpdateAsync(On(consent: false), other, null));
        var view = await w.Settings().UpdateAsync(On(), other, null);

        Assert.Equal(other, view.EnabledByUserId);
        Assert.Equal(AiWorld.Now.AddDays(1), view.EnabledAt);
    }

    [Fact]
    public async Task Update_SwitchOff_NeedsNoConsent()
    {
        using var w = new AiWorld();
        await w.Settings().UpdateAsync(On(), w.ActorId, null);

        var view = await w.Settings().UpdateAsync(Off(), w.ActorId, null);

        Assert.False(view.IsEnabled);
    }

    [Fact]
    public async Task Update_Switch_IsAuditedAsAiSettingsChangedWithBeforeAndAfter()
    {
        using var w = new AiWorld();

        await w.Settings().UpdateAsync(On(requests: 50), w.ActorId, "corr-9");
        await w.Settings().UpdateAsync(Off(), w.ActorId, "corr-10");

        var events = await AuditAsync(w);
        Assert.Equal(2, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal(AuditTargets.CompanyAiSettings, e.TargetType);
            Assert.Equal(w.CompanyId, e.CompanyId);
            Assert.Equal(w.ActorId, e.ActorUserId);
        });
        Assert.Null(events[0].Before);
        Assert.Contains("\"isEnabled\":true", events[0].After);
        Assert.Contains("\"monthlyRequestCap\":50", events[0].After);
        Assert.Contains("\"isEnabled\":true", events[1].Before);
        Assert.Contains("\"isEnabled\":false", events[1].After);
        Assert.Equal("corr-9", events[0].CorrelationId);
    }

    [Fact]
    public async Task Update_NothingChanged_WritesNoSecondAuditEvent()
    {
        using var w = new AiWorld();
        await w.Settings().UpdateAsync(On(requests: 10), w.ActorId, null);

        await w.Settings().UpdateAsync(On(consent: false, requests: 10), w.ActorId, null);

        Assert.Single(await AuditAsync(w));
    }

    [Theory]
    [InlineData(AiVoiceMode.Browser)]
    [InlineData(AiVoiceMode.Provider)]
    public async Task Update_VoiceModeOtherThanOffInPhase1_Throws400OnVoiceMode(AiVoiceMode mode)
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Settings().UpdateAsync(On(voice: mode), w.ActorId, null));

        Assert.Equal("voiceMode", ex.Field);
        Assert.Empty(await w.Db.CompanyAiSettings.ToListAsync());
    }

    [Fact]
    public async Task Update_UndefinedVoiceMode_Throws400OnVoiceMode()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Settings().UpdateAsync(On(voice: (AiVoiceMode)42), w.ActorId, null));

        Assert.Equal("voiceMode", ex.Field);
    }

    [Theory]
    [InlineData(0, null, "monthlyRequestCap")]
    [InlineData(-5, null, "monthlyRequestCap")]
    [InlineData(null, 0L, "monthlyTokenCap")]
    [InlineData(null, -1L, "monthlyTokenCap")]
    public async Task Update_NonPositiveCap_Throws400OnTheCapField(int? requests, long? tokens, string field)
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Settings().UpdateAsync(On(requests: requests, tokens: tokens), w.ActorId, null));

        Assert.Equal(field, ex.Field);
    }

    [Fact]
    public async Task Update_ClearingTheCaps_StoresNull()
    {
        using var w = new AiWorld();
        await w.Settings().UpdateAsync(On(requests: 10, tokens: 5000), w.ActorId, null);

        var view = await w.Settings().UpdateAsync(On(consent: false), w.ActorId, null);

        Assert.Null(view.MonthlyRequestCap);
        Assert.Null(view.MonthlyTokenCap);
    }

    [Fact]
    public async Task Update_InvalidatesTheCapabilitiesCache()
    {
        using var w = new AiWorld();
        await w.AddConnectionAsync();
        var assist = w.Assist();
        Assert.Equal(AiUnavailableReasons.CompanyDisabled, (await assist.GetCapabilitiesAsync(true)).UnavailableReason);   // caches "company off" for 30 s

        await w.Settings().UpdateAsync(On(), w.ActorId, null);

        Assert.True((await assist.GetCapabilitiesAsync(true)).TextAssist);
    }

    [Fact]
    public async Task Update_SwitchOff_InvalidatesTheCacheSoCapabilitiesTurnOffAtOnce()
    {
        using var w = new AiWorld();
        await w.AddConnectionAsync();
        await w.Settings().UpdateAsync(On(), w.ActorId, null);
        var assist = w.Assist();
        Assert.True((await assist.GetCapabilitiesAsync(true)).TextAssist);

        await w.Settings().UpdateAsync(Off(), w.ActorId, null);

        Assert.Equal(AiUnavailableReasons.CompanyDisabled, (await assist.GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task Update_CacheEntryIsRemovedOnSave()
    {
        using var w = new AiWorld();
        w.Cache.Set(AiCompanySwitch.CacheKey(w.CompanyId), AiCompanySwitch.Off);

        await w.Settings().UpdateAsync(On(), w.ActorId, null);

        Assert.False(w.Cache.TryGetValue(AiCompanySwitch.CacheKey(w.CompanyId), out _));
    }

    [Fact]
    public async Task Get_ReportsUsageProviderAndKillSwitch()
    {
        using var w = new AiWorld();
        await w.Settings().UpdateAsync(On(), w.ActorId, null);
        await w.AddConnectionAsync();
        await w.SeedUsageAsync(requests: 7);
        w.Options.CurrentValue.Enabled = false;

        var v = await w.Settings().GetAsync();

        Assert.Equal(7, v.RequestsThisMonth);
        Assert.True(v.ProviderConfigured);
        Assert.False(v.DeploymentEnabled);
    }
}

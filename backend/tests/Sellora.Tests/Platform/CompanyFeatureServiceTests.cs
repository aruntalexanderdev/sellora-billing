using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Features;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Platform;

/// <summary>GS-D12/D14/D15: per-company feature switch (no row = disabled), 30 s cache invalidated on toggle, audited toggles, no audit when unchanged.</summary>
public class CompanyFeatureServiceTests
{
    private sealed class World
    {
        public DbContextOptions<SelloraDbContext> Options { get; } = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        public IMemoryCache Cache { get; } = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10_000, TrackStatistics = true });
        public Company A { get; } = new() { Id = Guid.NewGuid(), Code = "AAA", Name = "A", IsActive = true };
        public Company B { get; } = new() { Id = Guid.NewGuid(), Code = "BBB", Name = "B", IsActive = true };
        public Guid Actor { get; } = Guid.NewGuid();

        public World()
        {
            using var db = Db(new CompanyContext());
            db.Companies.AddRange(A, B);
            db.SaveChanges();
        }

        public SelloraDbContext Db(CompanyContext context) => new(Options, context, TestCompany.Branch);

        /// <summary>A platform request: no company context.</summary>
        public (CompanyFeatureService Service, SelloraDbContext Db) Platform()
        {
            var context = new CompanyContext();
            var db = Db(context);
            return (new CompanyFeatureService(db, context, Cache), db);
        }
    }

    [Fact]
    public async Task NoRow_MeansDisabled_AndEnabledSetIsEmpty()
    {
        var w = new World();
        var (service, _) = w.Platform();

        Assert.False(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch));
        Assert.Empty(await service.GetEnabledAsync(w.A.Id));
    }

    [Fact]
    public async Task Set_Enables_OnlyThatCompany_AndAuditsOldAndNew()
    {
        var w = new World();
        var (service, db) = w.Platform();

        var outcome = await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, " pilot ", w.Actor, "corr-1");

        Assert.Equal(CompanyFeatureOutcome.Changed, outcome);
        Assert.True(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch));
        Assert.False(await service.IsEnabledAsync(w.B.Id, CompanyFeatureCatalog.GlobalSearch)); // AC28: company Y unaffected
        Assert.Equal(["GlobalSearch"], await service.GetEnabledAsync(w.A.Id));
        var row = db.CompanyFeatures.IgnoreQueryFilters().Single();
        Assert.Equal((w.A.Id, true, w.Actor), (row.CompanyId, row.IsEnabled, row.UpdatedByUserId));
        var audit = Assert.Single(db.PlatformAuditEvents);
        Assert.Equal(PlatformAuditActions.CompanyFeatureChanged, audit.Action);
        Assert.Equal("platform.company_feature_changed", audit.Action);
        Assert.Equal((PlatformAuditTargets.Company, w.A.Id, w.A.Id, w.Actor, "pilot", "corr-1"), (audit.TargetType, audit.TargetId, audit.CompanyId, audit.ActorUserId, audit.Reason, audit.CorrelationId));
        Assert.Contains("\"isEnabled\":false", audit.Before);
        Assert.Contains("\"isEnabled\":true", audit.After);
        Assert.Contains("GlobalSearch", audit.After);
    }

    [Fact]
    public async Task Set_UnchangedValue_WritesNoRowAndNoAudit()
    {
        var w = new World();
        var (service, db) = w.Platform();

        // No row + disabled = unchanged.
        Assert.Equal(CompanyFeatureOutcome.Unchanged, await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, false, "x", w.Actor));
        Assert.Equal(CompanyFeatureOutcome.Changed, await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "x", w.Actor));
        Assert.Equal(CompanyFeatureOutcome.Unchanged, await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "x", w.Actor));

        Assert.Equal(1, db.PlatformAuditEvents.Count());
        Assert.Equal(1, db.CompanyFeatures.IgnoreQueryFilters().Count());
    }

    [Fact]
    public async Task Set_BackToDisabled_UpdatesTheRow_AuditsAgain_AndTurnsTheFeatureOff()
    {
        var w = new World();
        var (service, db) = w.Platform();
        await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "on", w.Actor);

        await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, false, "off", w.Actor);

        Assert.False(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch));
        Assert.Equal(1, db.CompanyFeatures.IgnoreQueryFilters().Count());
        Assert.Equal(2, db.PlatformAuditEvents.Count());
    }

    [Fact]
    public async Task Reads_AreCachedPerCompany_UntilTheEntryIsRemoved()
    {
        var w = new World();
        var (service, _) = w.Platform();
        Assert.False(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch)); // caches the empty set

        // Another instance enabled it behind this cache's back: the stale answer is served (accepted risk R2, TTL 30 s)...
        using (var other = w.Db(CompanyContext.For(w.A.Id)))
        {
            other.CompanyFeatures.Add(new CompanyFeature { Id = Guid.NewGuid(), CompanyId = w.A.Id, FeatureCode = CompanyFeatureCatalog.GlobalSearch, IsEnabled = true });
            other.SaveChanges();
        }
        Assert.False(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch));

        // ...until the entry is removed (what a toggle does).
        w.Cache.Remove(CompanyFeatureService.CacheKey(w.A.Id));
        Assert.True(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch));
    }

    [Fact]
    public async Task Cache_UsesSizeOneEntries_WithA30SecondTtl()
    {
        var w = new World();
        var (service, _) = w.Platform();

        await service.GetEnabledAsync(w.A.Id);

        Assert.Equal(1, w.Cache.GetCurrentStatistics()!.CurrentEstimatedSize);
        Assert.Equal(TimeSpan.FromSeconds(30), CompanyFeatureService.CacheTtl);
    }

    [Fact]
    public async Task Toggle_InvalidatesTheCache_SoTheNextReadSeesTheNewValue()
    {
        var w = new World();
        var (service, _) = w.Platform();
        Assert.False(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch)); // warms the cache

        await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "on", w.Actor);

        Assert.False(w.Cache.TryGetValue(CompanyFeatureService.CacheKey(w.A.Id), out _));
        Assert.True(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch));
    }

    [Fact]
    public async Task Set_Validation_UnknownCode_MissingReason_AndUnknownCompany()
    {
        var w = new World();
        var (service, db) = w.Platform();

        var code = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetAsync(w.A.Id, "Nope", true, "x", w.Actor));
        var blank = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "  ", w.Actor));
        var tooLong = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, new string('x', 501), w.Actor));

        Assert.Equal(("code", "reason", "reason"), (code.Field, blank.Field, tooLong.Field));
        Assert.Equal(CompanyFeatureOutcome.NotFound, await service.SetAsync(Guid.NewGuid(), CompanyFeatureCatalog.GlobalSearch, true, "x", w.Actor));
        Assert.Empty(db.PlatformAuditEvents);
    }

    [Fact]
    public async Task List_ReturnsTheWholeCatalogue_WithSwitchesAndAudit_OrNullForAnUnknownCompany()
    {
        var w = new World();
        var (service, _) = w.Platform();
        await service.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "on", w.Actor);

        var a = await service.ListAsync(w.A.Id);
        var b = await service.ListAsync(w.B.Id);

        Assert.Equal(CompanyFeatureCatalog.All.Select(f => f.Code), a!.Select(r => r.Code));
        var row = Assert.Single(a!, r => r.Code == CompanyFeatureCatalog.GlobalSearch);
        Assert.Equal((CompanyFeatureCatalog.GlobalSearch, true, w.Actor), (row.Code, row.IsEnabled, row.UpdatedByUserId));
        Assert.NotNull(row.UpdatedAt);
        Assert.All(a!.Where(r => r.Code != CompanyFeatureCatalog.GlobalSearch), r => Assert.False(r.IsEnabled));
        Assert.Equal(CompanyFeatureCatalog.All.Count, b!.Count);
        Assert.All(b!, r => Assert.False(r.IsEnabled));
        Assert.Null(await service.ListAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task CompanyRequest_ReadsOnlyItsOwnFlags()
    {
        var w = new World();
        var (platform, _) = w.Platform();
        await platform.SetAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch, true, "on", w.Actor);

        var context = CompanyContext.For(w.B.Id);
        var service = new CompanyFeatureService(w.Db(context), context, new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 }));

        Assert.False(await service.IsEnabledAsync(w.B.Id, CompanyFeatureCatalog.GlobalSearch));
        Assert.True(await service.IsEnabledAsync(w.A.Id, CompanyFeatureCatalog.GlobalSearch)); // explicit CompanyId: answers for the asked company only
    }
}

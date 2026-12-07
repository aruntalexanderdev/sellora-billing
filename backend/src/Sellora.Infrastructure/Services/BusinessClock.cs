using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Time;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Issue #80: resolves the business time zone of the current company / a branch and derives business dates from it.
/// Order: branch <c>TimeZoneId</c> → branch country (only when it differs from the company's country) → company <c>TimeZoneId</c>
/// → company country → <see cref="BusinessTime.DefaultTimeZoneId"/>. A stored id the host cannot resolve is skipped.
/// Scoped (one per request): zones are cached for the lifetime of the instance.
/// </summary>
public sealed class BusinessClock(SelloraDbContext db, TimeProvider? time = null) : IBusinessClock
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Dictionary<Guid, TimeZoneInfo> branchZones = [];
    private CompanyZone? company;

    private sealed record CompanyZone(Guid? CountryId, TimeZoneInfo Zone);

    public DateTimeOffset UtcNow => clock.GetUtcNow();

    public async Task<TimeZoneInfo> GetTimeZoneAsync(Guid? branchId = null, CancellationToken ct = default)
    {
        if (db.CompanyContext.CompanyId is null) return BusinessTime.DefaultTimeZone; // platform / background work without a company
        var companyZone = await CompanyAsync(ct);
        if (branchId is not { } bid) return companyZone.Zone;
        if (branchZones.TryGetValue(bid, out var cached)) return cached;

        // Branch-filter bypass only (the Company filter stays on): a document's branch may be outside the caller's working branches.
        var branch = await db.Branches.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(b => b.Id == bid)
            .Select(b => new
            {
                b.TimeZoneId,
                b.CountryId,
                CountryCode = b.CountryId == null ? null : db.Countries.Where(c => c.Id == b.CountryId).Select(c => c.Code).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);

        var zone = branch is null
            ? companyZone.Zone
            : BusinessTime.TryFindTimeZone(branch.TimeZoneId)
              ?? (branch.CountryId is not null && branch.CountryId != companyZone.CountryId ? BusinessTime.TryFindTimeZone(BusinessTime.TimeZoneIdForCountry(branch.CountryCode)) : null)
              ?? companyZone.Zone;
        branchZones[bid] = zone;
        return zone;
    }

    public async Task<DateOnly> TodayAsync(Guid? branchId = null, CancellationToken ct = default) =>
        BusinessTime.Today(clock, await GetTimeZoneAsync(branchId, ct));

    public async Task<(DateTimeOffset? From, DateTimeOffset? To)> DayRangeAsync(DateOnly? from, DateOnly? to, Guid? branchId = null, CancellationToken ct = default) =>
        from is null && to is null ? (null, null) : BusinessTime.DayRange(from, to, await GetTimeZoneAsync(branchId, ct));

    private async Task<CompanyZone> CompanyAsync(CancellationToken ct)
    {
        if (company is not null) return company;
        var settings = await db.BusinessSettings.AsNoTracking()
            .Select(s => new
            {
                s.TimeZoneId,
                s.CountryId,
                CountryCode = s.CountryId == null ? null : db.Countries.Where(c => c.Id == s.CountryId).Select(c => c.Code).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        var zone = BusinessTime.TryFindTimeZone(settings?.TimeZoneId) ?? BusinessTime.TimeZoneForCountry(settings?.CountryCode);
        return company = new CompanyZone(settings?.CountryId, zone);
    }
}

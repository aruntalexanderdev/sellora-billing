using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Time;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Issue #80: "today" for tax-version validity. A tax version's EffectiveFrom is a legal date of the profile's country, so it switches at
/// local midnight of that country (a GST change effective 1 April applies from 00:00 IST, not 05:30), whatever branch or server asks.
/// </summary>
public static class TaxDates
{
    public static DateOnly Today(TimeProvider? time, string? countryCode) =>
        BusinessTime.Today(time ?? TimeProvider.System, BusinessTime.TimeZoneForCountry(countryCode));

    public static async Task<DateOnly> TodayAsync(SelloraDbContext db, Guid countryId, TimeProvider? time, CancellationToken ct)
    {
        var code = await db.Countries.AsNoTracking().Where(c => c.Id == countryId).Select(c => c.Code).FirstOrDefaultAsync(ct);
        return Today(time, code);
    }
}

namespace Sellora.Domain.Abstractions;

/// <summary>
/// Issue #80: the business clock of the current company. Business dates come from the zone of a branch (its own zone, else its country),
/// else of the company (stored zone, else country), else <see cref="Time.BusinessTime.DefaultTimeZoneId"/>.
/// Use it for every "today" and every local date filter; keep <see cref="TimeProvider"/> for UTC timestamps.
/// </summary>
public interface IBusinessClock
{
    /// <summary>Current UTC instant (from the injected <see cref="TimeProvider"/>).</summary>
    DateTimeOffset UtcNow { get; }

    /// <summary>The zone that applies to a branch of the current company, or to the company when <paramref name="branchId"/> is null.</summary>
    Task<TimeZoneInfo> GetTimeZoneAsync(Guid? branchId = null, CancellationToken ct = default);

    /// <summary>Today's business date for a branch (or the company).</summary>
    Task<DateOnly> TodayAsync(Guid? branchId = null, CancellationToken ct = default);

    /// <summary>UTC bounds of an inclusive local date filter (see <see cref="Time.BusinessTime.DayRange"/>).</summary>
    Task<(DateTimeOffset? From, DateTimeOffset? To)> DayRangeAsync(DateOnly? from, DateOnly? to, Guid? branchId = null, CancellationToken ct = default);
}

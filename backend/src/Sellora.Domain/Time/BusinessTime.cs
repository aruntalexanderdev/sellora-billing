namespace Sellora.Domain.Time;

/// <summary>
/// Issue #80: business dates ("today", a document date, a report day) are calendar dates in the store's local time zone, never the UTC date.
/// Timestamps stay UTC (<c>timestamptz</c>); only the conversion to a date, and a date range back to UTC instants, goes through here.
/// Pure helpers, no I/O: <see cref="Abstractions.IBusinessClock"/> resolves which zone applies to a company or branch.
/// </summary>
public static class BusinessTime
{
    /// <summary>The zone used when neither a stored zone nor a known country applies (the platform's home market).</summary>
    public const string DefaultTimeZoneId = "Asia/Kolkata";

    // IANA ids. Every supported country has a single zone and no daylight saving, so a country decides its zone.
    private static readonly IReadOnlyDictionary<string, string> CountryZones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["IN"] = "Asia/Kolkata",
        ["AE"] = "Asia/Dubai",
        ["SA"] = "Asia/Riyadh",
        ["QA"] = "Asia/Qatar",
        ["KW"] = "Asia/Kuwait",
        ["BH"] = "Asia/Bahrain",
        ["OM"] = "Asia/Muscat",
    };

    // Fixed offsets for the ids above, used only if the host has no tz database (e.g. a slim container without tzdata).
    private static readonly IReadOnlyDictionary<string, TimeSpan> FallbackOffsets = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
    {
        ["Asia/Kolkata"] = TimeSpan.FromHours(5.5),
        ["Asia/Dubai"] = TimeSpan.FromHours(4),
        ["Asia/Muscat"] = TimeSpan.FromHours(4),
        ["Asia/Riyadh"] = TimeSpan.FromHours(3),
        ["Asia/Qatar"] = TimeSpan.FromHours(3),
        ["Asia/Kuwait"] = TimeSpan.FromHours(3),
        ["Asia/Bahrain"] = TimeSpan.FromHours(3),
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TimeZoneInfo?> Cache = new(StringComparer.Ordinal);

    /// <summary>The IANA zone id of a country code, or null when the country is not mapped.</summary>
    public static string? TimeZoneIdForCountry(string? countryCode) =>
        countryCode is not null && CountryZones.TryGetValue(countryCode.Trim(), out var id) ? id : null;

    /// <summary>The zone for an IANA id; null when the id is unknown (callers fall back, or reject it on input).</summary>
    public static TimeZoneInfo? TryFindTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return null;
        var id = timeZoneId.Trim();
        return Cache.GetOrAdd(id, static key =>
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(key); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                return FallbackOffsets.TryGetValue(key, out var offset) ? TimeZoneInfo.CreateCustomTimeZone(key, offset, key, key) : null;
            }
        });
    }

    /// <summary>True when the id names a zone this host can resolve (validation of a stored zone).</summary>
    public static bool IsValidTimeZoneId(string? timeZoneId) => TryFindTimeZone(timeZoneId) is not null;

    /// <summary>
    /// #80: input normalisation of a stored zone. Null or blank = automatic (null); otherwise a trimmed IANA id this host can resolve,
    /// else 400 on <paramref name="field"/>.
    /// </summary>
    public static string? NormalizeTimeZoneId(string? timeZoneId, string field = "timeZoneId")
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return null;
        var id = timeZoneId.Trim();
        if (id.Length > 64 || !IsValidTimeZoneId(id)) throw new Abstractions.DomainValidationException(field, "Choose a valid time zone.");
        return id;
    }

    /// <summary>The platform default zone (always resolvable).</summary>
    public static TimeZoneInfo DefaultTimeZone => TryFindTimeZone(DefaultTimeZoneId)!;

    /// <summary>The zone of a country, or the platform default.</summary>
    public static TimeZoneInfo TimeZoneForCountry(string? countryCode) => TryFindTimeZone(TimeZoneIdForCountry(countryCode)) ?? DefaultTimeZone;

    /// <summary>The first zone in the list that resolves, else the platform default.</summary>
    public static TimeZoneInfo Resolve(params string?[] timeZoneIds)
    {
        foreach (var id in timeZoneIds)
        {
            if (TryFindTimeZone(id) is { } zone) return zone;
        }
        return DefaultTimeZone;
    }

    /// <summary>The local calendar date of an instant in a zone.</summary>
    public static DateOnly ToDate(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    /// <summary>The local wall-clock time of an instant in a zone (Kind Unspecified).</summary>
    public static DateTime ToLocal(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).DateTime;

    /// <summary>Today's local date in a zone.</summary>
    public static DateOnly Today(TimeProvider time, TimeZoneInfo zone) => ToDate(time.GetUtcNow(), zone);

    /// <summary>The UTC instant at which a local date starts in a zone.</summary>
    public static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A midnight skipped by a DST jump does not exist; the day then starts at the first valid local minute.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>UTC bounds of an inclusive local date filter: <c>[start of from, start of the day after to)</c>; a missing side is open.</summary>
    public static (DateTimeOffset? From, DateTimeOffset? To) DayRange(DateOnly? from, DateOnly? to, TimeZoneInfo zone) =>
        (from is { } f ? StartOfDay(f, zone) : null, to is { } t ? StartOfDay(t.AddDays(1), zone) : null);
}

using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Entities;
using Sellora.Domain.Time;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Time;

/// <summary>Issue #80: business dates follow the store's local time zone, not UTC.</summary>
public class BusinessDateTests
{
    // 2026-03-31T19:00Z = 1 April 00:30 IST = 31 March 23:00 in the Gulf (UTC+4).
    private static readonly DateTimeOffset JustAfterIstMidnight = new(2026, 3, 31, 19, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static async Task<(SelloraDbContext Db, Country India, Country Uae)> SeedAsync(string? companyCountry)
    {
        var db = TestCompany.NewDb(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var india = new Country { Id = Guid.NewGuid(), Code = "IN", Name = "India" };
        var uae = new Country { Id = Guid.NewGuid(), Code = "AE", Name = "United Arab Emirates" };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        db.AddRange(india, uae, inr, new BusinessSettings
        {
            Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id,
            CountryId = companyCountry switch { "IN" => india.Id, "AE" => uae.Id, _ => null },
        });
        await db.SaveChangesAsync();
        return (db, india, uae);
    }

    // ---- pure helpers -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("IN", "2026-04-01")]
    [InlineData("AE", "2026-03-31")]
    [InlineData("OM", "2026-03-31")]
    [InlineData("QA", "2026-03-31")]
    [InlineData("XX", "2026-04-01")] // unmapped country: platform default (IST)
    [InlineData(null, "2026-04-01")]
    public void Today_UsesTheCountryZone(string? countryCode, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), BusinessTime.Today(new FixedClock(JustAfterIstMidnight), BusinessTime.TimeZoneForCountry(countryCode)));

    [Fact]
    public void DayRange_IsTheLocalDayInUtc()
    {
        var day = new DateOnly(2026, 4, 1);
        var (from, to) = BusinessTime.DayRange(day, day, BusinessTime.TimeZoneForCountry("IN"));

        Assert.Equal(new DateTimeOffset(2026, 3, 31, 18, 30, 0, TimeSpan.Zero), from);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 18, 30, 0, TimeSpan.Zero), to);
        // a movement at 00:30 IST on 1 April is in the day; one at 23:59 IST on 31 March is not
        Assert.True(JustAfterIstMidnight >= from && JustAfterIstMidnight < to);
        Assert.False(new DateTimeOffset(2026, 3, 31, 18, 29, 0, TimeSpan.Zero) >= from);
    }

    [Fact]
    public void DayRange_OpenSidesStayOpen()
    {
        var (from, to) = BusinessTime.DayRange(null, null, BusinessTime.DefaultTimeZone);
        Assert.Null(from);
        Assert.Null(to);
    }

    [Fact]
    public void TryFindTimeZone_RejectsUnknownIds()
    {
        Assert.Null(BusinessTime.TryFindTimeZone("Mars/Olympus_Mons"));
        Assert.False(BusinessTime.IsValidTimeZoneId(""));
        Assert.True(BusinessTime.IsValidTimeZoneId("Asia/Dubai"));
    }

    [Fact]
    public void TaxDates_SwitchAtTheCountrysMidnight()
    {
        var clock = new FixedClock(JustAfterIstMidnight);
        Assert.Equal(new DateOnly(2026, 4, 1), TaxDates.Today(clock, "IN")); // a GST version effective 1 April is current at 00:30 IST
        Assert.Equal(new DateOnly(2026, 3, 31), TaxDates.Today(clock, "AE"));
    }

    // ---- company / branch resolution ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("IN", "2026-04-01")]
    [InlineData("AE", "2026-03-31")]
    [InlineData(null, "2026-04-01")]
    public async Task TodayAsync_UsesTheCompanyCountry(string? companyCountry, string expected)
    {
        var (db, _, _) = await SeedAsync(companyCountry);
        var clock = new BusinessClock(db, new FixedClock(JustAfterIstMidnight));

        Assert.Equal(DateOnly.Parse(expected), await clock.TodayAsync());
    }

    [Fact]
    public async Task TodayAsync_BranchCountryOverridesTheCompany()
    {
        var (db, _, uae) = await SeedAsync("IN");
        var dubai = BranchBuilder.Extra("DXB", "Dubai");
        dubai.CountryId = uae.Id;
        db.Branches.Add(dubai);
        await db.SaveChangesAsync();
        var clock = new BusinessClock(db, new FixedClock(JustAfterIstMidnight));

        Assert.Equal(new DateOnly(2026, 3, 31), await clock.TodayAsync(dubai.Id));
        Assert.Equal(new DateOnly(2026, 4, 1), await clock.TodayAsync(TestCompany.MainBranchId)); // no branch country: the company's
        Assert.Equal(new DateOnly(2026, 4, 1), await clock.TodayAsync());
    }

    // ---- Option B: stored zones --------------------------------------------------------------------------------------

    [Fact]
    public async Task TodayAsync_StoredCompanyZoneBeatsTheCountry()
    {
        var (db, _, _) = await SeedAsync("IN");
        (await db.BusinessSettings.SingleAsync()).TimeZoneId = "Asia/Dubai";
        await db.SaveChangesAsync();

        Assert.Equal(new DateOnly(2026, 3, 31), await new BusinessClock(db, new FixedClock(JustAfterIstMidnight)).TodayAsync());
    }

    [Fact]
    public async Task TodayAsync_UnresolvableStoredZoneFallsBackToTheCountry()
    {
        var (db, _, _) = await SeedAsync("AE");
        (await db.BusinessSettings.SingleAsync()).TimeZoneId = "Mars/Olympus_Mons"; // written outside the API
        await db.SaveChangesAsync();

        Assert.Equal(new DateOnly(2026, 3, 31), await new BusinessClock(db, new FixedClock(JustAfterIstMidnight)).TodayAsync());
    }

    [Fact]
    public async Task TodayAsync_StoredBranchZoneBeatsEverything()
    {
        var (db, _, uae) = await SeedAsync("IN");
        var muscat = BranchBuilder.Extra("MCT", "Muscat");
        muscat.CountryId = uae.Id;
        muscat.TimeZoneId = "Asia/Kolkata"; // explicit override wins over the branch country
        db.Branches.Add(muscat);
        await db.SaveChangesAsync();

        Assert.Equal(new DateOnly(2026, 4, 1), await new BusinessClock(db, new FixedClock(JustAfterIstMidnight)).TodayAsync(muscat.Id));
    }

    [Fact]
    public async Task TodayAsync_BranchInTheCompanysCountryFollowsTheCompanyZone()
    {
        var (db, india, _) = await SeedAsync("IN");
        (await db.BusinessSettings.SingleAsync()).TimeZoneId = "Asia/Dubai";
        var kochi = BranchBuilder.Extra("KOC", "Kochi");
        kochi.CountryId = india.Id; // same country as the company: the company's explicit zone applies, not the country mapping
        db.Branches.Add(kochi);
        await db.SaveChangesAsync();

        Assert.Equal(new DateOnly(2026, 3, 31), await new BusinessClock(db, new FixedClock(JustAfterIstMidnight)).TodayAsync(kochi.Id));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData(" Asia/Dubai ", "Asia/Dubai")]
    public void NormalizeTimeZoneId_BlankIsAutomatic_IdsAreTrimmed(string? input, string? expected) =>
        Assert.Equal(expected, BusinessTime.NormalizeTimeZoneId(input));

    [Fact]
    public void NormalizeTimeZoneId_RejectsUnknownIds()
    {
        var ex = Assert.Throws<DomainValidationException>(() => BusinessTime.NormalizeTimeZoneId("Asia/Atlantis"));
        Assert.Equal("timeZoneId", ex.Field);
    }

    [Fact]
    public async Task BranchService_StoresTheZone_OmittedKeepsIt_BlankClearsIt()
    {
        var (db, _, _) = await SeedAsync("IN");
        var service = new BranchService(db, new StockLocationUsageService(db));
        var branch = await service.CreateAsync(new Sellora.Domain.Companies.CreateBranchInput("DXB", "Dubai", null, null, null, null, null, null, null, TimeZoneId: " Asia/Dubai "), Guid.NewGuid());
        Assert.Equal("Asia/Dubai", branch.TimeZoneId);

        branch = await service.UpdateAsync(branch.Id, new Sellora.Domain.Companies.UpdateBranchInput("Dubai Mall", null, null, null, null, null, null, null), Guid.NewGuid());
        Assert.Equal("Asia/Dubai", branch!.TimeZoneId); // an old client that does not post it leaves it alone

        branch = await service.UpdateAsync(branch.Id, new Sellora.Domain.Companies.UpdateBranchInput("Dubai Mall", null, null, null, null, null, null, null, TimeZoneId: ""), Guid.NewGuid());
        Assert.Null(branch!.TimeZoneId);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            service.UpdateAsync(branch.Id, new Sellora.Domain.Companies.UpdateBranchInput("Dubai Mall", null, null, null, null, null, null, null, TimeZoneId: "Nowhere/City"), Guid.NewGuid()));
        Assert.Equal("timeZoneId", ex.Field);
    }

    // ---- services use the business date -------------------------------------------------------------------------------

    [Fact]
    public async Task FinancialAccount_FutureCheckCountsFromTheLocalDate()
    {
        var (db, _, _) = await SeedAsync("IN");
        var accounts = new FinancialAccountService(db, new BusinessClock(db, new FixedClock(JustAfterIstMidnight)));

        // Local today is 1 April at 00:30 IST (UTC: 31 March); the one-day grace allows 2 April, not 3 April.
        var account = await accounts.CreateAsync(new CreateAccountInput("Till", FinancialAccountKind.Cash, null, 0m, new DateOnly(2026, 4, 2)), Guid.NewGuid());
        Assert.NotEqual(Guid.Empty, account.Id);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            accounts.CreateAsync(new CreateAccountInput("Safe", FinancialAccountKind.Cash, null, 0m, new DateOnly(2026, 4, 3)), Guid.NewGuid()));
        Assert.Equal("OpeningDate", ex.Field);
    }

    [Fact]
    public async Task FinancialAccount_GulfCompanyCountsFromItsOwnDate()
    {
        var (db, _, _) = await SeedAsync("AE");
        var accounts = new FinancialAccountService(db, new BusinessClock(db, new FixedClock(JustAfterIstMidnight)));

        // 23:00 on 31 March in Dubai: tomorrow is 1 April, so 2 April is in the future there.
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            accounts.CreateAsync(new CreateAccountInput("Till", FinancialAccountKind.Cash, null, 0m, new DateOnly(2026, 4, 2)), Guid.NewGuid()));
    }
}

/// <summary>#80 guard: production code derives business dates through <see cref="BusinessTime"/> / <see cref="IBusinessClock"/>, never from the UTC date.</summary>
public class BusinessDateSourceGuardTests
{
    private static readonly string[] Forbidden =
    [
        "DateOnly.FromDateTime(DateTime.UtcNow",
        "DateOnly.FromDateTime(DateTime.Now",
        "DateOnly.FromDateTime(DateTime.Today",
        "GetUtcNow().UtcDateTime)",
        ".UtcDateTime)", // DateOnly.FromDateTime(x.UtcDateTime): the UTC calendar date of an instant
    ];

    private static string SrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Sellora.Infrastructure"))) dir = dir.Parent;
        return dir is null ? throw new DirectoryNotFoundException("backend/src not found from " + AppContext.BaseDirectory) : Path.Combine(dir.FullName, "src");
    }

    [Fact]
    public void ProductionSource_NeverTakesTheUtcCalendarDate()
    {
        var offenders = Directory.EnumerateFiles(SrcRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(x => x.Text.Contains("DateOnly.FromDateTime") && Forbidden.Any(x.Text.Contains) && !x.Text.TrimStart().StartsWith("//"))
            .Select(x => $"{x.File}:{x.Line}")
            .ToList();

        Assert.True(offenders.Count == 0, "Use IBusinessClock / BusinessTime for business dates (#80): " + string.Join(", ", offenders));
    }
}

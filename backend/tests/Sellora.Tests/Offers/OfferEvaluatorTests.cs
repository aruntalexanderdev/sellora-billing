using Sellora.Domain.Entities;
using Sellora.Domain.Offers;

namespace Sellora.Tests.Offers;

/// <summary>R5a offer rules as pure functions: when an offer runs (AC7, AC8), what it gives (AC3), which one wins (BR15) and how it stops at cost (BR19).</summary>
public class OfferEvaluatorTests
{
    private static Offer Offer(OfferKind kind = OfferKind.LinePercent, decimal value = 10m, decimal? max = null, short days = 127, string? from = null, string? to = null, bool below = false, int age = 0) => new()
    {
        Id = Guid.NewGuid(), Name = "x", Kind = kind, Value = value, MaxDiscount = max, Weekdays = days, WindowStart = from is null ? null : TimeOnly.Parse(from), WindowEnd = to is null ? null : TimeOnly.Parse(to),
        StartsAt = new(2026, 12, 21), EndsAt = new(2027, 1, 4), AllowBelowCost = below, CreatedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddDays(-age),
    };

    private const short MonToFri = 0b0011111, Saturday = 0b0100000;

    [Theory] // 28 Dec 2026 is a Monday
    [InlineData("2026-12-28T16:59:59", false)]
    [InlineData("2026-12-28T17:00:00", true)]
    [InlineData("2026-12-28T18:59:59", true)]
    [InlineData("2026-12-28T19:00:00", false)]
    [InlineData("2026-12-27T18:00:00", false)] // Sunday
    public void RunsAt_DailyWindow_StartInclusive_EndExclusive_OnChosenDays(string at, bool runs) =>
        Assert.Equal(runs, OfferEvaluator.RunsAt(Offer(days: MonToFri, from: "17:00", to: "19:00"), DateTime.Parse(at)));

    [Theory] // Saturday 26 December 22:00 to 02:00
    [InlineData("2026-12-26T01:00:00", false)]
    [InlineData("2026-12-26T21:59:59", false)]
    [InlineData("2026-12-26T22:00:00", true)]
    [InlineData("2026-12-27T01:00:00", true)]
    [InlineData("2026-12-27T02:00:00", false)]
    [InlineData("2026-12-27T23:00:00", false)]
    public void RunsAt_WindowOverMidnight_BelongsToTheDayItStartedOn(string at, bool runs) =>
        Assert.Equal(runs, OfferEvaluator.RunsAt(Offer(days: Saturday, from: "22:00", to: "02:00"), DateTime.Parse(at)));

    [Fact]
    public void RunsAt_Period_StartInclusive_EndExclusive()
    {
        var o = Offer();
        Assert.True(OfferEvaluator.RunsAt(o, o.StartsAt));
        Assert.False(OfferEvaluator.RunsAt(o, o.StartsAt.AddTicks(-1)));
        Assert.False(OfferEvaluator.RunsAt(o, o.EndsAt));
    }

    [Fact]
    public void Discounts_RoundHalfUp_StopAtTheirMaximum_AndAFlatAmountCountsUnits()
    {
        Assert.Equal(50m, OfferEvaluator.LineDiscount(Offer(max: 50m), 1000m, 1m, 2));
        Assert.Equal(3.34m, OfferEvaluator.LineDiscount(Offer(), 33.35m, 1m, 2)); // 3.335
        Assert.Equal(30m, OfferEvaluator.LineDiscount(Offer(OfferKind.LineAmount, 10m), 999m, 3m, 2));
        Assert.Equal(15.38m, OfferEvaluator.LineDiscount(Offer(OfferKind.LineAmount, 12.3m), 999m, 1.25m, 2));
        Assert.Equal(100m, OfferEvaluator.BillDiscount(Offer(OfferKind.BillAmount, 100m), 5000m, 2));
    }

    [Fact]
    public void Best_TakesTheLargestSaving_AndTheOlderOfferOnATie()
    {
        var (newer, older, small) = (Offer(age: 1), Offer(age: 9), Offer(age: 30));

        var best = OfferEvaluator.Best([(newer, 20m), (small, 19.99m), (older, 20m)], 100m, _ => true, 2);

        Assert.Equal((older, 20m), (best!.Offer, best.Amount));
        Assert.Null(OfferEvaluator.Best([(newer, 0m)], 100m, _ => true, 2));
        Assert.Equal(15m, OfferEvaluator.Best([(newer, 20m)], 15m, _ => true, 2)!.Amount);
    }

    [Theory]
    [InlineData(12.34)]
    [InlineData(0.01)]
    [InlineData(99.99)]
    [InlineData(100)]
    public void Best_ReducesToTheLargestDiscountThatKeepsTheCost(double limit)
    {
        var best = OfferEvaluator.Best([(Offer(), 100m)], 100m, d => d <= (decimal)limit, 2);
        Assert.Equal((decimal)limit, best!.Amount);
    }

    [Fact]
    public void Best_ComparesAfterTheCostLimit_AndAnOfferAllowedBelowCostIsNotLimited()
    {
        var (big, allowed) = (Offer(age: 5), Offer(below: true));
        Assert.Equal(allowed, OfferEvaluator.Best([(big, 80m), (allowed, 40m)], 100m, d => d <= 30m, 2)!.Offer);
        Assert.Equal((big, 30m), OfferEvaluator.Best([(Offer(age: 1), 90m), (big, 80m)], 100m, d => d <= 30m, 2) is { } b ? (b.Offer, b.Amount) : default); // both reduced to 30: the older one
        Assert.Null(OfferEvaluator.Best([(big, 80m)], 100m, _ => false, 2)); // already below cost: no offer (E11)
    }
}

using Sellora.Domain.Entities;
using Sellora.Domain.Taxes;

namespace Sellora.Domain.Offers;

/// <summary>What an offer is matched against on one cart line. <see cref="PriceEligible"/> is false for a price typed or changed by hand (BR16).</summary>
public sealed record OfferLine(Guid ProductId, Guid ProductUnitId, Guid? CategoryId, Guid? SubcategoryId, bool PriceEligible);

/// <summary>The offer chosen for a line or a bill and the amount it gives, always above zero.</summary>
public sealed record AppliedOffer(Offer Offer, decimal Amount);

/// <summary>
/// The offer rules (R5a), pure and deterministic: no database, no clock, decimals only. The caller supplies the branch's wall-clock time and a check that says whether a
/// discount keeps the line or bill at or above cost, so this class never sees a cost.
/// </summary>
public static class OfferEvaluator
{
    /// <summary>BR5: inside the period (end exclusive), on a chosen weekday, inside the daily window. A window over midnight belongs to the day it started on.</summary>
    public static bool RunsAt(Offer offer, DateTime local)
    {
        if (local < offer.StartsAt || local >= offer.EndsAt) return false;
        if (offer.WindowStart is not { } from || offer.WindowEnd is not { } to) return OnDay(offer, local);
        var time = TimeOnly.FromDateTime(local);
        if (from < to) return time >= from && time < to && OnDay(offer, local);
        return time >= from ? OnDay(offer, local) : time < to && OnDay(offer, local.AddDays(-1));
    }

    private static bool OnDay(Offer offer, DateTime day) => (offer.Weekdays & (1 << (((int)day.DayOfWeek + 6) % 7))) != 0; // Monday = bit 0

    public static bool Matches(Offer offer, OfferLine line) => line.PriceEligible && (offer.Kind is OfferKind.LinePercent or OfferKind.LineAmount) && offer.Targets.Any(t => t.TargetType switch
    {
        // BR3: a flat amount belongs to the unit it names; a percent without a unit covers every unit of the product.
        OfferTargetType.Product => t.ProductId == line.ProductId && (t.ProductUnitId == line.ProductUnitId || (t.ProductUnitId is null && offer.Kind == OfferKind.LinePercent)),
        OfferTargetType.Category => t.CategoryId == line.CategoryId,
        _ => t.SubcategoryId == line.SubcategoryId,
    });

    /// <summary>What a line offer gives before any limit of the line: percent of the line amount (at most its maximum), or the amount for each sold unit.</summary>
    public static decimal LineDiscount(Offer offer, decimal gross, decimal qty, int precision) =>
        offer.Kind == OfferKind.LineAmount ? TaxMoney.Round(offer.Value * qty, precision) : Percent(offer, gross, precision);

    /// <summary>What a bill offer gives on <paramref name="amount"/>, the entered amounts after line discounts.</summary>
    public static decimal BillDiscount(Offer offer, decimal amount, int precision) => offer.Kind == OfferKind.BillAmount ? offer.Value : Percent(offer, amount, precision);

    private static decimal Percent(Offer offer, decimal amount, int precision)
    {
        var discount = TaxMoney.Round(amount * offer.Value / 100m, precision);
        return offer.MaxDiscount is { } max ? Math.Min(discount, max) : discount;
    }

    /// <summary>
    /// The single offer that saves most (BR15). Each is limited to <paramref name="cap"/>, and to the cost through <paramref name="keepsCost"/> unless it may go below it (BR19), before they
    /// are compared. A tie goes to the older offer. Null when none gives anything.
    /// </summary>
    public static AppliedOffer? Best(IEnumerable<(Offer Offer, decimal Discount)> candidates, decimal cap, Func<decimal, bool> keepsCost, int precision)
    {
        var all = candidates.Select(c => (c.Offer, Discount: Math.Min(c.Discount, cap))).Where(c => c.Discount > 0m).ToList();
        // One check of the largest discount covers all smaller ones; only when it fails is the exact limit looked for.
        var largest = all.Where(c => !c.Offer.AllowBelowCost).Select(c => c.Discount).DefaultIfEmpty(0m).Max();
        var limit = largest > 0m && !keepsCost(largest) ? LargestAtCost(largest, keepsCost, precision) : largest;

        var best = all.Select(c => new AppliedOffer(c.Offer, c.Offer.AllowBelowCost ? c.Discount : Math.Min(c.Discount, limit)))
            .Where(a => a.Amount > 0m).OrderByDescending(a => a.Amount).ThenBy(a => a.Offer.CreatedAt).ThenBy(a => a.Offer.Id).FirstOrDefault();
        // With tax-inclusive prices the rounding can put a smaller discount one step under the cost although a larger one passed: check the one that is used.
        if (best is { Offer.AllowBelowCost: false } && best.Amount != limit && !keepsCost(best.Amount))
        {
            var kept = LargestAtCost(best.Amount, keepsCost, precision);
            best = kept > 0m ? best with { Amount = kept } : null;
        }
        return best;
    }

    /// <summary>The largest discount, in the currency's smallest step, that <paramref name="keepsCost"/> accepts; 0 when even no discount is below cost. Found by halving, because the
    /// value before tax of a tax-inclusive price depends on the calculator's rounding.</summary>
    private static decimal LargestAtCost(decimal cap, Func<decimal, bool> keepsCost, int precision)
    {
        if (cap <= 0 || !keepsCost(0m)) return 0m;
        var step = 1m;
        for (var i = 0; i < precision; i++) step /= 10m;
        decimal low = 0m, high = Math.Floor(cap / step) + 1m; // low is accepted, high is not (or is past the cap)
        while (high - low > 1m)
        {
            var middle = Math.Floor((low + high) / 2m);
            if (middle * step <= cap && keepsCost(middle * step)) low = middle;
            else high = middle;
        }
        return low * step;
    }
}

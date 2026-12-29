using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Offers;
using Sellora.Domain.Sales;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>A line whose product, unit, quantity and price were checked (nothing calculated yet). R3a: <see cref="Index"/> is the line's position in the request (errors use it); a split part keeps it. <see cref="ListPrice"/> is null for a line priced from the MRP or by hand.</summary>
internal sealed record PreparedLine(int Index, SaleLineInput Input, Product Product, ProductUnit Unit, decimal BaseQty, decimal? ListPrice)
{
    public SalesLinePriceSource PriceSource { get; init; } = SalesLinePriceSource.List;
    /// <summary>R3b: the level whose list row supplied <see cref="ListPrice"/> and its scope; null with no list price.</summary>
    public PriceLevel? PriceLevelUsed { get; init; }
    public PriceScope? PriceScope { get; init; }
    /// <summary>R3b: the price the same chain gives at the customer's default level (the cheaper-level check); null when none.</summary>
    public decimal? DefaultLevelListPrice { get; init; }
    public IReadOnlyList<BatchAllocator.PlannedDraw> Draws { get; init; } = [];
    /// <summary>R5a: preview only, the location cannot cover the line; it has no draws.</summary>
    public bool StockShort { get; init; }
    /// <summary>R5a: the line's offer (every part of a split line names it) and this part's share of its amount, apart from the manual discount in <see cref="Input"/>.</summary>
    public Offer? Offer { get; init; }
    /// <summary>R5a: the entered price is the list price, or the MRP suggestion of a line without one.</summary>
    public bool AtReferencePrice { get; init; }
    public decimal OfferDiscount { get; init; }
    /// <summary>Preview only: what a short line would cost at the newest batch's cost, so its offers stop about where the save would stop them.</summary>
    public decimal ShortCost { get; init; }
    /// <summary>What the goods of this part cost, from the batches it draws. Internal: never returned or named in a message.</summary>
    public decimal Cost => StockShort ? ShortCost : Draws.Sum(d => d.Allocation.QtyBaseUnits * d.Allocation.UnitCost);
    public MrpValue? Mrp { get; init; }
    public decimal? CheckUnitPrice { get; init; }
    public bool AboveMrp { get; init; }
    public string? AboveMrpReasonText { get; init; }
}

/// <summary>
/// How a sale is priced (R5a): line rules and list prices, FIFO plan and MRP split, MRP check, tax calculator. One implementation for the save
/// (<see cref="SalesService"/>, which holds the product, location and stock locks around these steps) and the POS preview
/// (<see cref="SalePreviewService"/>, no locks), so the total a cashier sees is the total that is saved. Nothing here writes.
/// </summary>
internal static class SalePricing
{
    /// <summary>The masters and open prices of a cart, read once for all lines.</summary>
    internal sealed record LineData(
        IReadOnlyDictionary<Guid, Product> Products, IReadOnlyDictionary<Guid, ProductUnit> Units, IReadOnlyDictionary<Guid, List<PriceResolver.OpenPrice>> OpenPrices);

    /// <summary>The save calls this under the product KEY SHARE locks, so units and prices cannot change before it commits.</summary>
    public static async Task<LineData> LoadAsync(SelloraDbContext db, IReadOnlyList<SaleLineInput> lines, Guid branchId, CancellationToken ct)
    {
        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var unitIds = lines.Select(l => l.ProductUnitId).Distinct().ToList();
        return new LineData(
            await db.Products.Include(p => p.BaseUnit).Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct),
            await db.ProductUnits.Include(u => u.Unit).Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct),
            await PriceResolver.LoadOpenAsync(db, unitIds, branchId, ct));
    }

    /// <summary>Checks every line; the errors of all lines are added to <paramref name="errors"/>, so the POS can mark all rows at once.</summary>
    public static List<PreparedLine> PrepareLines(
        IReadOnlyList<SaleLineInput> lines, LineData data, bool canOverridePrice, int precision, Guid branchId, PriceLevel level, PriceLevel defaultLevel, List<FieldError> errors)
    {
        var prepared = new List<PreparedLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            try
            {
                prepared.Add(PrepareLine(i, lines[i], data, canOverridePrice, precision, branchId, level, defaultLevel));
            }
            catch (DomainValidationException ex)
            {
                errors.AddRange(ex.Errors);
            }
        }
        return prepared;
    }

    /// <summary>Plans FIFO per line in input order (cumulative, nothing is consumed), settles the price of lines without a list price from the batch MRP, and
    /// splits lines by MRP. <paramref name="allowShortage"/> (preview): a line the location cannot cover is priced whole instead of refused.</summary>
    public static async Task<List<PreparedLine>> PlanAndSplitAsync(
        SelloraDbContext db, Guid locationId, IReadOnlyList<PreparedLine> prepared, bool canOverridePrice, int precision, bool allowShortage, CancellationToken ct, SaleOffers? offers = null)
    {
        var productIds = prepared.Select(l => l.Product.Id).Distinct().ToList();
        var unitsByProduct = (await db.ProductUnits.AsNoTracking().Where(u => productIds.Contains(u.ProductId)).ToListAsync(ct))
            .GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => (IReadOnlyList<ProductUnit>)g.ToList());
        var plannedByBatch = new Dictionary<Guid, decimal>();
        var parts = new List<PreparedLine>();
        var errors = new List<FieldError>();
        foreach (var line in prepared)
        {
            IReadOnlyList<BatchAllocator.PlannedDraw> plan;
            try
            {
                plan = await BatchAllocator.PlanFifoAsync(db, locationId, line.Product.Id, line.BaseQty, plannedByBatch,
                    shortBy => new DomainValidationException("lines", $"Batch stock is short by {StockQuantity.Format(shortBy)} for this item — cannot complete the sale."), ct);
            }
            catch (DomainValidationException) when (allowShortage)
            {
                // Preview only: the POS reports the shortage itself. The line is priced whole, without batches and so without an MRP.
                var unplanned = line with { StockShort = true, AtReferencePrice = line.ListPrice == line.Input.UnitPrice, PriceSource = line.ListPrice is null ? SalesLinePriceSource.Manual : line.PriceSource };
                if (offers is { HasLineOffers: true }) unplanned = unplanned with { ShortCost = line.BaseQty * await NewestCostAsync(db, line.Product.Id, ct) };
                parts.AddRange(ApplyLineOffer(unplanned, unplanned.AtReferencePrice, offers, precision, errors, l => SplitByMrp(l, [], [], precision)));
                continue;
            }
            var drawMrps = plan.Select(d => MrpOf(MrpResolver.Resolve(line.Unit, unitsByProduct[line.Product.Id], d.Allocation.Batch.Mrp, d.Allocation.Batch.MrpUnitFactor))).ToList();

            var settled = line;
            if (line.ListPrice is null)
            {
                // Reference price rule (same on the catalog/POS side): the reference price of an MRP-sourced line is the MRP of the first layer of THAT line's own
                // cumulative plan, i.e. after the base quantity drawn by earlier lines of the same product in this request. The catalog exposes mrpLayers (FIFO
                // order, baseQty + mrp) so the POS computes the same offset. Only the first layer counts, even when the line later splits across MRPs.
                if (!SettleUnlistedPrice(line, drawMrps[0]?.Snapshot, canOverridePrice, precision, errors, out var source)) continue;
                settled = line with { PriceSource = source };
            }
            settled = settled with { AtReferencePrice = (line.ListPrice ?? drawMrps[0]?.Snapshot) == line.Input.UnitPrice };
            parts.AddRange(ApplyLineOffer(settled, settled.AtReferencePrice, offers, precision, errors, l => SplitByMrp(l, plan, drawMrps, precision)));
        }
        if (errors.Count > 0) throw new DomainValidationException(errors.Distinct().ToList());
        return parts;
    }

    /// <summary>R5a: chooses the line's offer, then checks that the manual discount on top keeps the line at cost (BR14, BR15, BR19), and splits the line. Every figure is taken from the
    /// split parts through the tax calculator, so what is checked is what is saved. Without a matching offer the line is split exactly as before offers existed.</summary>
    private static IReadOnlyList<PreparedLine> ApplyLineOffer(
        PreparedLine line, bool priceEligible, SaleOffers? offers, int precision, List<FieldError> errors, Func<PreparedLine, IReadOnlyList<PreparedLine>> split)
    {
        if (offers is not { HasLineOffers: true }) return split(line);
        var target = new OfferLine(line.Product.Id, line.Unit.Id, line.Product.CategoryId, line.Product.SubcategoryId, priceEligible);
        var matching = offers.Live.Where(o => OfferEvaluator.Matches(o, target)).ToList();
        if (matching.Count == 0) return split(line);

        // The offer is judged on the full price, before any manual discount.
        var undiscounted = split(line with { Input = line.Input with { Discount = 0m } });
        var cap = undiscounted.Sum(p => Capacity(p, precision));
        var gross = TaxMoney.Round(line.Input.Qty * line.Input.UnitPrice, precision);
        var cost = undiscounted.Sum(p => p.Cost);
        bool KeepsCost(IReadOnlyList<PreparedLine> parts) => offers.ValueBeforeTax(parts) is { } value && value >= cost;

        var best = OfferEvaluator.Best(matching.Select(o => (o, OfferEvaluator.LineDiscount(o, gross, line.Input.Qty, precision))), cap,
            discount => KeepsCost(ShareDiscounts(undiscounted, null, discount, 0m, precision)), precision);
        if (best is null) return split(line);

        var manual = line.Input.Discount;
        if (manual > cap - best.Amount)
        {
            errors.Add(new FieldError($"lines[{line.Index}].discount", $"The discount on {line.Product.Name} is more than its price after the offer."));
            return [];
        }
        var parts = ShareDiscounts(undiscounted, best.Offer, best.Amount, manual, precision);
        if (manual > 0 && !best.Offer.AllowBelowCost && !KeepsCost(parts))
        {
            errors.Add(new FieldError($"lines[{line.Index}].discount", $"{line.Product.Name} already has an offer, so this discount is not allowed. Reduce or remove it."));
            return [];
        }
        return parts;
    }

    /// <summary>The most discount a part can carry: its amount rounded down, so discounts never exceed quantity x price in the database.</summary>
    private static decimal Capacity(PreparedLine part, int precision)
    {
        var step = (decimal)Math.Pow(10, precision);
        return Math.Floor(part.Input.Qty * part.Input.UnitPrice * step) / step;
    }

    /// <summary>E4: spreads the offer and the manual discount over the parts by amount; the shares add up exactly.</summary>
    private static IReadOnlyList<PreparedLine> ShareDiscounts(IReadOnlyList<PreparedLine> parts, Offer? offer, decimal offerAmount, decimal manual, int precision)
    {
        var room = parts.Select(p => Capacity(p, precision)).ToArray();
        var offerShares = TaxCalculator.Spread(offerAmount, room, precision, capByWeight: true);
        var manualShares = TaxCalculator.Spread(manual, room.Select((r, i) => r - offerShares[i]).ToArray(), precision, capByWeight: true);
        return parts.Select((p, i) => p with { Input = p.Input with { Discount = manualShares[i] }, Offer = offer, OfferDiscount = offerShares[i] }).ToList();
    }

    private static async Task<decimal> NewestCostAsync(SelloraDbContext db, Guid productId, CancellationToken ct) =>
        await db.PurchaseBatches.AsNoTracking().Where(b => b.ProductId == productId).OrderByDescending(b => b.CreatedAt).ThenByDescending(b => b.BatchSequence).Select(b => b.UnitCost).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The bill (R5a): the best bill offer, then the manual bill discount and the charges, through the tax calculator. The minimum is compared with the bill including tax after line discounts
    /// (BR4), and the floor is the cost of the whole bill (R5a-D10). Without live offers this is one plain calculation, as before offers existed.
    /// </summary>
    public static PricedBill CalculateBill(
        decimal? billDiscountPercent, decimal? billDiscountAmount, decimal billCharges, string discountField, PlaceOfSupplyResolution place,
        IReadOnlyDictionary<Guid, ResolvedLineRates> rates, IReadOnlyList<PreparedLine> parts, BusinessSettings settings, int precision, SaleOffers? offers)
    {
        TaxDocumentResult Price(decimal offer, decimal? percent, decimal? amount, decimal charges) => Calculate(percent, amount, charges, discountField, place, rates, parts, settings, precision, offer);

        AppliedOffer? applied = null;
        (string Name, decimal Missing)? next = null;
        var cost = parts.Sum(p => p.Cost);
        if (offers is { HasBillOffers: true })
        {
            var before = Price(0m, null, null, 0m);
            var amount = before.Lines.Sum(l => l.Gross - l.LineDiscount);
            var reached = offers.Live.Where(o => o.MinBillAmount is { } min && before.GrandTotal >= min).ToList();
            applied = OfferEvaluator.Best(reached.Select(o => (o, OfferEvaluator.BillDiscount(o, amount, precision))), amount,
                discount => TryPrice(() => Price(discount, null, null, 0m)) is { } priced && priced.TaxableTotal >= cost, precision);
            // Only an offer that would give more than the one already on the bill is worth buying more for.
            next = offers.Live.Where(o => o.MinBillAmount is { } min && before.GrandTotal < min && OfferEvaluator.BillDiscount(o, min, precision) > (applied?.Amount ?? 0m)).OrderBy(o => o.MinBillAmount).ThenBy(o => o.CreatedAt)
                .Select(o => ((string, decimal)?)(o.Name, o.MinBillAmount!.Value - before.GrandTotal)).FirstOrDefault();
        }

        var result = Price(applied?.Amount ?? 0m, billDiscountPercent, billDiscountAmount, billCharges);
        var used = parts.Where(p => p.OfferDiscount > 0).Select(p => p.Offer!).Concat(applied is null ? [] : [applied.Offer]).ToList();
        if (result.BillDiscountAmount > 0 && used.Count > 0 && !used.Any(o => o.AllowBelowCost) && result.TaxableTotal - result.ChargesTotal < cost)
        {
            throw new DomainValidationException(discountField, "This bill already has offers, so this bill discount is not allowed. Reduce or remove it.");
        }
        return new PricedBill(result, applied, next, used.Count > 0);
    }

    private static TaxDocumentResult? TryPrice(Func<TaxDocumentResult> price)
    {
        try { return price(); }
        catch (DomainValidationException) { return null; } // e.g. a per-unit tax larger than what is left: that discount is not possible
    }

    /// <summary>Marks the parts sold above their MRP. <paramref name="enforce"/> false (preview): marks only, so the cashier sees the total before giving a reason.</summary>
    public static List<PreparedLine> CheckMrp(
        IReadOnlyList<PreparedLine> lines, PlaceOfSupplyResolution place, IReadOnlyDictionary<Guid, ResolvedLineRates> rates, BusinessSettings settings, int precision, bool canOverridePrice, bool enforce)
    {
        // The MRP check: tax-inclusive unit price after line discount against the MRP (R3a-OQ7). The calculator runs on the parts without bill discount or charges.
        var errors = new List<FieldError>();
        var parts = lines.ToList();
        var checkCalc = parts.Any(p => p.Mrp is not null) ? Calculate(null, null, 0m, "billDiscount", place, rates, parts, settings, precision) : null;
        for (var k = 0; k < parts.Count; k++)
        {
            var part = parts[k];
            if (part.Mrp is not { } mrp) continue;
            var total = checkCalc!.Lines[k].LineTotal;
            var above = total > Math.Round(mrp.Exact(part.Input.Qty), precision, MidpointRounding.AwayFromZero);
            var reason = part.Input.AboveMrpReason?.Trim();
            if (above && enforce)
            {
                var shown = mrp.Snapshot.ToString("F" + precision, System.Globalization.CultureInfo.InvariantCulture);
                var name = part.Product.Name;
                if (settings.BlockSalesAboveMrp) errors.Add(new FieldError($"lines[{part.Index}].unitPrice", $"Selling {name} above its MRP ({shown}) is blocked."));
                else if (!canOverridePrice) errors.Add(new FieldError($"lines[{part.Index}].unitPrice", $"You are not allowed to sell {name} above its MRP ({shown})."));
                else if (string.IsNullOrEmpty(reason)) errors.Add(new FieldError($"lines[{part.Index}].aboveMrpReason", "Give a reason for selling above the MRP."));
                else if (reason.Length > 200) errors.Add(new FieldError($"lines[{part.Index}].aboveMrpReason", "The reason can have at most 200 characters."));
            }
            parts[k] = part with { CheckUnitPrice = Math.Round(total / part.Input.Qty, 4, MidpointRounding.AwayFromZero), AboveMrp = above, AboveMrpReasonText = above ? reason : null };
        }
        if (errors.Count > 0) throw new DomainValidationException(errors.Distinct().ToList());
        return parts;
    }

    // An MRP too small to keep as a positive 4-decimal snapshot is treated as no MRP.
    private static MrpValue? MrpOf(MrpValue? value) => value is { } v && v.Snapshot > 0 ? v : null;

    // A line with no list price (R3a): priced from the MRP of its first FIFO layer, or by hand with Sales.PriceOverride (OQ4). Selling below an MRP-suggested price
    // needs Sales.PriceOverride, like a list price (DQ3). Returns false (with the errors added) when the line cannot be sold.
    private static bool SettleUnlistedPrice(PreparedLine line, decimal? suggested, bool canOverridePrice, int precision, List<FieldError> errors, out SalesLinePriceSource source)
    {
        var input = line.Input;
        var unitDisplay = line.Unit.Label ?? line.Unit.Unit.Name;
        string Key(string field) => $"lines[{line.Index}].{field}";
        source = suggested is null ? SalesLinePriceSource.Manual : SalesLinePriceSource.Mrp;

        if (suggested is { } reference)
        {
            var differs = input.UnitPrice != reference;
            if (differs && !input.OverridePrice)
            {
                errors.Add(new FieldError(Key("unitPrice"), $"The price of {line.Product.Name} ({unitDisplay}) is now {reference:F2}. Refresh the item and try again."));
                return false;
            }
            if ((differs || input.OverridePrice || input.Discount > 0) && !canOverridePrice)
            {
                errors.Add(differs || input.OverridePrice
                    ? new FieldError(Key("unitPrice"), $"You are not allowed to change the price of {line.Product.Name}.")
                    : new FieldError(Key("discount"), $"You are not allowed to give a discount on {line.Product.Name}."));
                return false;
            }
        }
        else if (!input.OverridePrice || !canOverridePrice)
        {
            errors.Add(new FieldError(Key("productUnitId"), $"{unitDisplay} of {line.Product.Name} has no price. Set a price before selling it."));
            return false;
        }

        var gross = input.Qty * input.UnitPrice;
        if (input.Discount > gross)
        {
            errors.Add(new FieldError(Key("discount"), $"Discount on {line.Product.Name} cannot exceed the line amount of {gross:F2}."));
            return false;
        }
        return true;
    }

    // R3a-OQ3: one line per MRP among the batches the line draws from. The discount is split pro rata by base quantity (the last part takes the remainder). A part that
    // is not a whole amount of the sold unit keeps the line whole at the lowest MRP (DQ2).
    private static IReadOnlyList<PreparedLine> SplitByMrp(
        PreparedLine line, IReadOnlyList<BatchAllocator.PlannedDraw> plan, IReadOnlyList<MrpValue?> drawMrps, int precision)
    {
        var groups = Enumerable.Range(0, plan.Count).GroupBy(i => drawMrps[i]?.Key).ToList();
        if (groups.Count > 1)
        {
            var factor = line.Unit.ConversionFactorToBase;
            var parts = new List<(decimal BaseQty, decimal Qty, MrpValue? Mrp, List<BatchAllocator.PlannedDraw> Draws)>();
            foreach (var group in groups)
            {
                var draws = group.Select(i => plan[i]).ToList();
                var baseQty = draws.Sum(d => d.Allocation.QtyBaseUnits);
                var qty = baseQty / factor;
                if (Math.Round(qty, line.Unit.Unit.DecimalPlaces, MidpointRounding.AwayFromZero) != qty || qty * factor != baseQty)
                {
                    parts.Clear();
                    break;
                }
                parts.Add((baseQty, qty, drawMrps[group.First()], draws));
            }

            if (parts.Count > 1)
            {
                var result = new List<PreparedLine>();
                var discountLeft = line.Input.Discount;
                for (var i = 0; i < parts.Count; i++)
                {
                    var part = parts[i];
                    decimal discount;
                    if (i == parts.Count - 1)
                    {
                        discount = discountLeft;
                    }
                    else
                    {
                        var floor = (decimal)Math.Pow(10, precision);
                        // Clamped to what is left so the last part is never negative (rounding up on several parts could otherwise overshoot).
                        discount = Math.Min(Math.Min(Math.Round(line.Input.Discount * part.BaseQty / line.BaseQty, precision, MidpointRounding.AwayFromZero), discountLeft),
                            Math.Floor(part.Qty * line.Input.UnitPrice * floor) / floor);
                    }
                    if (discount > part.Qty * line.Input.UnitPrice)
                    {
                        throw new DomainValidationException($"lines[{line.Index}].discount", "The discount cannot be split across batches with different MRPs. Reduce it or sell the batches on separate lines.");
                    }
                    discountLeft -= discount;
                    result.Add(line with { Input = line.Input with { Qty = part.Qty, Discount = discount }, BaseQty = part.BaseQty, Draws = part.Draws, Mrp = part.Mrp });
                }
                return result;
            }
        }

        // One MRP (or the DQ2 fallback): the whole line, checked against the lowest MRP of its draws. Draws with no MRP (null) are not part of the minimum, so
        // under DQ2 a no-MRP draw is checked against the lowest MRP of the OTHER draws; with no MRP at all the line is unchecked.
        var lowest = drawMrps.Where(m => m is not null).OrderBy(m => m!.Value.Key).FirstOrDefault();
        return [line with { Draws = plan, Mrp = lowest }];
    }

    // The product, unit, quantity and price rules of a sale line. Errors are keyed lines[i].field so the POS can map them to the row.
    private static PreparedLine PrepareLine(int index, SaleLineInput input, LineData data, bool canOverridePrice, int precision, Guid branchId, PriceLevel level, PriceLevel defaultLevel)
    {
        string Key(string field) => $"lines[{index}].{field}";
        var errors = new List<FieldError>();
        void Fail(string field, string message) => errors.Add(new FieldError(Key(field), message));

        if (input.Qty <= 0) Fail("qty", "Quantity must be greater than zero.");
        if (input.UnitPrice < 0) Fail("unitPrice", "Unit price cannot be negative.");
        if (input.Discount < 0) Fail("discount", "Discount cannot be negative.");
        // The column is numeric(18,4): a finer discount would be rounded on save while the line and header totals were
        // computed from the unrounded value, so it is refused instead.
        // FI-D24: a discount is a money amount, so it has at most the base currency's decimals. It then never needs rounding, which keeps
        // CK_SalesInvoiceLines_Discount_WithinGross (Discount <= Qty * UnitPrice) true for a discount equal to an unrounded gross.
        else if (Math.Round(input.Discount, precision, MidpointRounding.AwayFromZero) != input.Discount)
        {
            Fail("discount", $"Discount can have at most {precision} decimal places.");
        }
        if (input.UnitPrice >= 0 && Math.Round(input.UnitPrice, 4, MidpointRounding.AwayFromZero) != input.UnitPrice)
        {
            Fail("unitPrice", "Unit price has too many decimals (at most 4).");
        }

        if (!data.Products.TryGetValue(input.ProductId, out var product))
        {
            Fail("productId", "Select a valid product.");
            throw new DomainValidationException(errors);
        }
        if (!product.IsActive) Fail("productId", $"{product.Name} is inactive.");

        if (!data.Units.TryGetValue(input.ProductUnitId, out var productUnit))
        {
            Fail("productUnitId", "Select a valid unit.");
            throw new DomainValidationException(errors);
        }
        if (productUnit.ProductId != product.Id)
        {
            Fail("productUnitId", "The selected unit does not belong to this product.");
            throw new DomainValidationException(errors);
        }
        var unitDisplay = productUnit.Label ?? productUnit.Unit.Name;
        if (!productUnit.IsActive) Fail("productUnitId", $"{unitDisplay} is no longer active.");
        else if (!productUnit.IsSellable) Fail("productUnitId", $"{unitDisplay} cannot be sold for {product.Name}.");
        if (errors.Count > 0) throw new DomainValidationException(errors);

        // The stored factor is snapshotted onto the line; history is never recomputed from configuration.
        StockQuantity.EnsureEnteredDecimals(input.Qty, productUnit.Unit.DecimalPlaces, unitDisplay, Key("qty"));
        var baseQty = input.Qty * productUnit.ConversionFactorToBase;
        StockQuantity.EnsureStorable(baseQty, Key("qty"));
        StockQuantity.EnsureWithinBaseDecimals(input.Qty, productUnit.Unit.ShortCode, baseQty, product.BaseUnit, Key("qty"));

        // The open list prices are stable here: the product KEY SHARE lock blocks PricingService.SetPriceAsync (FOR UPDATE). R3b: several rows can be open per unit (levels,
        // branch), so the shared resolver picks one: (branch, L) -> (company, L) -> (branch, Retail) -> (company, Retail). The list price is the shelf price in the
        // product's own basis (T16), so the entered price is compared and stored as it is.
        var openRows = data.OpenPrices.GetValueOrDefault(productUnit.Id) ?? [];
        if (PriceResolver.Resolve(openRows, level, branchId) is not { } resolved)
        {
            // R3a: no list price. The MRP suggestion or a manual price is settled after the FIFO plan (the batch decides the MRP): SettleUnlistedPrice.
            return new PreparedLine(index, input, product, productUnit, baseQty, null);
        }
        var list = resolved.Price;
        var atDefault = level == defaultLevel ? resolved : PriceResolver.Resolve(openRows, defaultLevel, branchId);

        var priceDiffers = input.UnitPrice != list;
        if (priceDiffers && !input.OverridePrice)
        {
            Fail("unitPrice", $"The price of {product.Name} ({unitDisplay}) is now {list:F2}. Refresh the item and try again.");
            throw new DomainValidationException(errors);
        }
        if ((priceDiffers || input.OverridePrice || input.Discount > 0) && !canOverridePrice)
        {
            if (priceDiffers || input.OverridePrice) Fail("unitPrice", $"You are not allowed to change the price of {product.Name}.");
            else Fail("discount", $"You are not allowed to give a discount on {product.Name}.");
            throw new DomainValidationException(errors);
        }

        var gross = input.Qty * input.UnitPrice;
        if (input.Discount > gross)
        {
            Fail("discount", $"Discount on {product.Name} cannot exceed the line amount of {gross:F2}.");
            throw new DomainValidationException(errors);
        }
        return new PreparedLine(index, input, product, productUnit, baseQty, list)
        {
            PriceLevelUsed = resolved.LevelUsed, PriceScope = resolved.Scope, DefaultLevelListPrice = atDefault?.Price,
        };
    }

    // The tax calculator on the cart as entered (base currency precision). Its field names are mapped to the request's: the bill discount is whichever of
    // percent/amount the caller sent; lines[i].unitPrice, discount and qty are the request's own names.
    public static TaxDocumentResult Calculate(
        decimal? billDiscountPercent, decimal? billDiscountAmount, decimal billCharges, string discountField, PlaceOfSupplyResolution place,
        IReadOnlyDictionary<Guid, ResolvedLineRates> rates, IReadOnlyList<PreparedLine> lines, BusinessSettings settings, int precision, decimal billOffer = 0m)
    {
        var calcLines = lines.Select(l => new TaxCalcLine(
            l.Input.Qty, l.BaseQty, l.Input.UnitPrice, l.Input.Discount + l.OfferDiscount, 0m, SalesTaxRules.PriceIncludesTax(l.Product, settings), rates[l.Product.Id].Rates)).ToList();
        try
        {
            return TaxCalculator.Calculate(new TaxCalcDocument(
                precision, place.Place, PartyTaxStatus.Unspecified, billDiscountPercent, billDiscountAmount, billCharges, calcLines) { BillOfferAmount = billOffer });
        }
        catch (DomainValidationException ex)
        {
            // The calculator numbers the (possibly split) lines; the request's errors use the request's own index.
            throw new DomainValidationException(ex.Errors.Select(e => e with { Field = e.Field == "billDiscount" ? discountField : RequestIndex(e.Field, lines) }).ToList());
        }
    }

    private static string RequestIndex(string field, IReadOnlyList<PreparedLine> lines)
    {
        var match = System.Text.RegularExpressions.Regex.Match(field, @"^lines\[(\d+)\](.*)$");
        return match.Success && int.Parse(match.Groups[1].Value) is var k && k < lines.Count ? $"lines[{lines[k].Index}]{match.Groups[2].Value}" : field;
    }
}

/// <summary>A priced bill (R5a): the tax result, the bill offer that applied, the nearest bill offer not reached yet, and whether any offer (line or bill) applied.</summary>
internal sealed record PricedBill(TaxDocumentResult Tax, AppliedOffer? BillOffer, (string Name, decimal Missing)? NextBillOffer, bool HasOffers);

/// <summary>The offers that run for one sale, read once (AC25), with what is needed to value a line before tax.</summary>
internal sealed class SaleOffers(IReadOnlyList<Offer> live, PlaceOfSupplyResolution place, IReadOnlyDictionary<Guid, ResolvedLineRates> rates, BusinessSettings settings, int precision)
{
    public IReadOnlyList<Offer> Live { get; } = live;
    public bool HasLineOffers { get; } = live.Any(o => o.Kind is OfferKind.LinePercent or OfferKind.LineAmount);
    public bool HasBillOffers { get; } = live.Any(o => o.Kind is OfferKind.BillPercent or OfferKind.BillAmount);

    /// <summary>Null when the discount leaves an amount the calculator cannot tax.</summary>
    public decimal? ValueBeforeTax(IReadOnlyList<PreparedLine> parts)
    {
        try { return SalePricing.Calculate(null, null, 0m, "billDiscount", place, rates, parts, settings, precision).TaxableTotal; }
        catch (DomainValidationException) { return null; }
    }

    /// <summary>
    /// The approved offers of <paramref name="branchId"/> that run now at the bill's level; none for a back-dated or future-dated bill (BR21). The branch is matched here and not left to the Branch
    /// filter, which in a write request lets every branch of the caller through. <paramref name="utcNow"/> is the server's one timestamp for the whole request.
    /// </summary>
    public static async Task<IReadOnlyList<Offer>> LoadAsync(
        SelloraDbContext db, IBusinessClock clock, DateTimeOffset utcNow, Guid branchId, PriceLevel level, DateOnly invoiceDate, CancellationToken ct)
    {
        var now = Sellora.Domain.Time.BusinessTime.ToLocal(utcNow, await clock.GetTimeZoneAsync(branchId, ct));
        if (DateOnly.FromDateTime(now) != invoiceDate) return [];
        var offers = await db.Offers.AsNoTracking().Include(o => o.Targets).AsSplitQuery()
            .Where(o => o.Status == OfferStatus.Approved && o.StartsAt <= now && o.EndsAt > now
                && (o.BranchId == branchId || (o.BranchId == null && (o.AllBranches || o.Branches.Any(b => b.BranchId == branchId))))
                && o.PriceLevels.Any(l => l.PriceLevel == level))
            .ToListAsync(ct);
        return offers.Where(o => OfferEvaluator.RunsAt(o, now)).ToList();
    }
}

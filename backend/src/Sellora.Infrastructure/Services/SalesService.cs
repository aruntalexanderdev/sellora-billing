using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Payments;

namespace Sellora.Infrastructure.Services;

public class SalesService(SelloraDbContext db, IEffectivePermissionService? permissions = null, ITaxResolver? taxResolver = null, IBusinessClock? businessClock = null) : ISalesService
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);

    private readonly ITaxResolver resolver = taxResolver ?? new TaxResolver(db);

    public async Task<Guid> ResolveSellingLocationAsync(Guid? stockLocationId, CancellationToken ct = default)
    {
        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        var companyLevel = await StockLocationRules.HasCompanyLevelAsync(permissions, "Sales.Create", ct);
        return await StockLocationRules.ResolveAsync(db, PostingKind.Sale, stockLocationId, branch.Id, companyLevel, ct);
    }

    public async Task<SalesInvoice> CreateSaleAsync(CreateSaleInput input, Guid createdByUserId, CancellationToken ct = default)
    {
        if (input.Lines.Count == 0)
        {
            throw new DomainValidationException("lines", "Add at least one item.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, createdByUserId, Idempotency.Sale, input.IdempotencyKey, ct) is { } existingId)
        {
            // The stored rows (lines and their tax rows) are returned, never recalculated.
            return await db.SalesInvoices.Include(i => i.Lines).ThenInclude(l => l.Taxes).SingleOrDefaultAsync(i => i.Id == existingId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
        }

        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == input.CustomerId, ct)
            ?? throw new DomainValidationException("customerId", "Select a valid customer.");
        if (!customer.IsActive)
        {
            throw new DomainValidationException("customerId", "This customer is inactive.");
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        // R3b: the bill's price level L = the cashier's choice, else the customer's default (the walk-in customer is always Retail).
        var customerDefaultLevel = customer.IsWalkIn ? PriceLevel.Retail : customer.DefaultPriceLevel;
        var billLevel = input.PriceLevel ?? customerDefaultLevel;
        PaymentReferences.EnsureAmountDecimals(input.PaidAmount, "PaidAmount");
        // UPI-D14 / CB-D2 / CB-D4: UPI, card and bank transfer payments need a Bank-kind account and their proof; a UTR is claimed below, under the advisory lock.
        // A sale with nothing paid ignores the account and every payment extra.
        var details = input.PaidAmount > 0
            ? await ValidateReceivedPaymentAsync(input.PaymentMethod, input.AccountId, branch.Id, input.Utr, input.Reference, input.CardLast4, input.CardNetwork, input.ReceivedOn, input.InvoiceDate, ct)
            : new ReceivedPayment(null, null);

        // TP-4 (BR19a): a whole-bill discount needs Sales.BillDiscount at the working branch. The controller answers 403 first; this is the same check for
        // every other caller. Without a permission service it fails closed, like the other permission checks of this service.
        var discountField = input.BillDiscountPercent is not null ? "billDiscountPercent" : "billDiscountAmount";
        if ((input.BillDiscountPercent is > 0 || input.BillDiscountAmount is > 0) && !await CanGiveBillDiscountAsync(branch.Id, ct))
        {
            throw new DomainValidationException(discountField, "You are not allowed to give a whole-bill discount.");
        }

        var invoiceNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Invoice, branch, ct);

        // Phase 8b: issued from the requested location (a store or vehicle that can sell), else the working branch's store.
        // A central vehicle needs Sales.Create company-wide. Re-read and re-checked under the location lock below.
        var companyLevel = await StockLocationRules.HasCompanyLevelAsync(permissions, "Sales.Create", ct);
        var locationId = await StockLocationRules.ResolveAsync(db, PostingKind.Sale, input.StockLocationId, branch.Id, companyLevel, ct);

        var invoice = new SalesInvoice
        {
            Id = Guid.NewGuid(),
            InvoiceNo = invoiceNo,
            BranchId = branch.Id,
            StockLocationId = locationId,
            CustomerId = customer.Id,
            // PD-D27/PD-D29: the party as it is today, frozen on the invoice; prints read these, never the live customer.
            CustomerName = customer.Name,
            CustomerPhone = customer.Phone,
            CustomerAddress = customer.Address,
            CustomerGstin = customer.Gstin,
            CustomerStateName = customer.IsWalkIn || customer.StateId is not { } customerStateId
                ? null
                : await db.States.AsNoTracking().Where(st => st.Id == customerStateId).Select(st => st.Name).FirstOrDefaultAsync(ct),
            InvoiceDate = input.InvoiceDate,
            PaymentMethod = input.PaymentMethod,
            Status = SalesStatus.Completed,
            CreatedByUserId = createdByUserId,
            BillDiscountPercent = input.BillDiscountPercent,
            PriceLevel = billLevel,
        };

        // FI-D24 Q1a: money is rounded per line to the base currency precision; header totals are sums of rounded line values.
        var precision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;
        var companyId = db.CompanyContext.RequireCompanyId();
        var settings = await db.BusinessSettings.AsNoTracking().Where(s => s.CompanyId == companyId).SingleAsync(ct);

        // Product KEY SHARE before building lines: a concurrent product-unit edit (FOR UPDATE) waits for this sale to
        // commit, so the factors snapshotted below cannot change underneath it. StockItems locks follow (§5.4).
        await StockLocks.LockProductsKeyShareAsync(db, input.Lines.Select(l => l.ProductId), ct);

        // TP-4: place of supply (BR12; a walk-in customer is intra-state) and the sales rate sets valid on the invoice date (BR5). The profiles are then locked
        // FOR KEY SHARE (after the products, before the locations and StockItems: no new deadlock path) so a version cannot be superseded under this sale, and the
        // versions are resolved again under the lock (TP3-Q6).
        var place = await resolver.ResolvePlaceOfSupplyAsync(TaxDirection.Sale, branch.Id, customer.Id, ct);
        var productIds = input.Lines.Select(l => l.ProductId).ToList();
        var rates = await resolver.ResolveRateSetsAsync(TaxDirection.Sale, place.CountryId, input.InvoiceDate, productIds, "lines", ct);
        await StockLocks.LockTaxProfilesKeyShareAsync(db, rates.Values.Select(r => r.Rates.ProfileId), ct);
        if (db.Database.IsRelational())
        {
            var again = await resolver.ResolveRateSetsAsync(TaxDirection.Sale, place.CountryId, input.InvoiceDate, productIds, "lines", ct);
            if (again.Any(kv => !rates.TryGetValue(kv.Key, out var first) || first.Rates.VersionId != kv.Value.Rates.VersionId || first.Rates.ProfileId != kv.Value.Rates.ProfileId))
            {
                throw new DomainValidationException("lines", "A tax rate changed while the sale was being saved. Review the tax and save again.");
            }
        }

        // ---- 1. validate every line (units, quantities, prices), collecting the errors of all lines
        var errors = new List<FieldError>();
        var prepared = new List<PreparedLine>(input.Lines.Count);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            try
            {
                prepared.Add(await PrepareLineAsync(i, input.Lines[i], input.CanOverridePrice, precision, branch.Id, billLevel, customerDefaultLevel, ct));
            }
            catch (DomainValidationException ex)
            {
                errors.AddRange(ex.Errors);
            }
        }
        // TP-5a (T11): GST-taxable product without an HSN is an error once the company's HsnRequiredFrom date is reached.
        errors.AddRange(HsnRules.DocumentErrors(settings.HsnRequiredFrom, input.InvoiceDate, productIds, rates));
        if (errors.Count > 0) throw new DomainValidationException(errors);

        // R3b-OQ4 / DQ2: billing at another level than the customer's default is allowed freely only when it is not cheaper. Decided per line by the actual resolved prices
        // (same chain at both levels): if any list-priced line is lower at L than at the default, Sales.PriceOverride is needed.
        if (billLevel != customerDefaultLevel && !input.CanOverridePrice
            && prepared.Any(l => l.ListPrice is { } atLevel && l.DefaultLevelListPrice is { } atDefault && atLevel < atDefault))
        {
            throw new DomainValidationException("priceLevel", $"You are not allowed to bill {customer.Name} at {billLevel} prices.");
        }

        // ---- 2. stock locks and the shortage check (R3a: before the calculator, because the FIFO plan decides each line's MRP). Requested base quantity per
        // product, summed across lines, so a product picked in two different units (e.g. one bag + some loose kg) can't together oversell stock.
        // Hold each product's stock lock from here to commit, so the availability check and the FIFO batch consumption below see the same, current quantities.
        var requestedBaseQtyByProduct = new Dictionary<Guid, decimal>();
        foreach (var line in prepared)
        {
            requestedBaseQtyByProduct[line.Product.Id] = requestedBaseQtyByProduct.GetValueOrDefault(line.Product.Id) + line.BaseQty;
        }
        await StockLocks.LockLocationsKeyShareAsync(db, [locationId], ct);
        await StockLocationRules.ResolveAsync(db, PostingKind.Sale, locationId, branch.Id, companyLevel, ct);
        var stockItems = await StockLocks.EnsureAndLockStockItemsAsync(db, requestedBaseQtyByProduct.Keys.Select(id => (locationId, id)), ct);

        if (await StockAvailability.FindShortageAsync(db, stockItems,
                requestedBaseQtyByProduct.Select(r => new StockAvailability.Requirement(locationId, r.Key, r.Value)), ct) is { } shortage)
        {
            var product = await db.Products.Include(p => p.BaseUnit).SingleAsync(p => p.Id == shortage.ProductId, ct);
            var code = product.BaseUnit.ShortCode;
            throw new DomainValidationException("lines", $"Only {StockQuantity.Format(shortage.Available)} {code} of {product.Name} in stock — cannot sell {StockQuantity.Format(shortage.Requested)} {code}.");
        }

        // ---- 3. plan FIFO per line in input order (cumulative, nothing is consumed yet), resolve each draw's MRP, settle the price of lines with no list price, then
        // split every line by MRP (R3a-OQ3 / DQ2).
        var unitsByProduct = (await db.ProductUnits.AsNoTracking().Where(u => productIds.Contains(u.ProductId)).ToListAsync(ct))
            .GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => (IReadOnlyList<ProductUnit>)g.ToList());
        var plannedByBatch = new Dictionary<Guid, decimal>();
        var parts = new List<PreparedLine>();
        errors.Clear();
        foreach (var line in prepared)
        {
            var plan = await BatchAllocator.PlanFifoAsync(db, locationId, line.Product.Id, line.BaseQty, plannedByBatch,
                shortBy => new DomainValidationException("lines", $"Batch stock is short by {StockQuantity.Format(shortBy)} for this item — cannot complete the sale."), ct);
            var drawMrps = plan.Select(d => MrpOf(MrpResolver.Resolve(line.Unit, unitsByProduct[line.Product.Id], d.Allocation.Batch.Mrp, d.Allocation.Batch.MrpUnitFactor))).ToList();

            var settled = line;
            if (line.ListPrice is null)
            {
                // Reference price rule (same on the catalog/POS side): the reference price of an MRP-sourced line is the MRP of the first layer of THAT line's own
                // cumulative plan, i.e. after the base quantity drawn by earlier lines of the same product in this request. The catalog exposes mrpLayers (FIFO
                // order, baseQty + mrp) so the POS computes the same offset. Only the first layer counts, even when the line later splits across MRPs.
                if (!SettleUnlistedPrice(line, drawMrps[0]?.Snapshot, input.CanOverridePrice, precision, errors, out var source)) continue;
                settled = line with { PriceSource = source };
            }
            parts.AddRange(SplitByMrp(settled, plan, drawMrps, precision));
        }
        if (errors.Count > 0) throw new DomainValidationException(errors.Distinct().ToList());

        // ---- 4. the MRP check: tax-inclusive unit price after line discount against the MRP (R3a-OQ7). The calculator runs on the parts without bill discount or charges.
        var checkCalc = parts.Any(p => p.Mrp is not null) ? Calculate(null, null, 0m, discountField, place, rates, parts, settings, precision) : null;
        for (var k = 0; k < parts.Count; k++)
        {
            var part = parts[k];
            if (part.Mrp is not { } mrp) continue;
            var total = checkCalc!.Lines[k].LineTotal;
            var above = total > Math.Round(mrp.Exact(part.Input.Qty), precision, MidpointRounding.AwayFromZero);
            var reason = part.Input.AboveMrpReason?.Trim();
            if (above)
            {
                var shown = mrp.Snapshot.ToString("F" + precision, System.Globalization.CultureInfo.InvariantCulture);
                var name = part.Product.Name;
                if (settings.BlockSalesAboveMrp) errors.Add(new FieldError($"lines[{part.Index}].unitPrice", $"Selling {name} above its MRP ({shown}) is blocked."));
                else if (!input.CanOverridePrice) errors.Add(new FieldError($"lines[{part.Index}].unitPrice", $"You are not allowed to sell {name} above its MRP ({shown})."));
                else if (string.IsNullOrEmpty(reason)) errors.Add(new FieldError($"lines[{part.Index}].aboveMrpReason", "Give a reason for selling above the MRP."));
                else if (reason.Length > 200) errors.Add(new FieldError($"lines[{part.Index}].aboveMrpReason", "The reason can have at most 200 characters."));
            }
            parts[k] = part with { CheckUnitPrice = Math.Round(total / part.Input.Qty, 4, MidpointRounding.AwayFromZero), AboveMrp = above, AboveMrpReasonText = above ? reason : null };
        }
        if (errors.Count > 0) throw new DomainValidationException(errors.Distinct().ToList());

        // ---- 5. the calculator on the parts (bill discount and charges), then the checks that need its result
        var calc = Calculate(input.BillDiscountPercent, input.BillDiscountAmount, input.BillCharges, discountField, place, rates, parts, settings, precision);
        SalesTaxRules.EnsureBillDiscountCap(calc, settings.MaxBillDiscountPercent, precision, discountField);
        if (input.ExpectedGrandTotal is { } expected && expected != calc.GrandTotal)
        {
            throw new DomainValidationException("expectedGrandTotal", $"The total is now {calc.GrandTotal.ToString("F" + precision, System.Globalization.CultureInfo.InvariantCulture)}.");
        }

        // ---- 6. build the lines and issue the stock exactly as planned
        var warnings = new List<SaleWarning>();
        var warnedProducts = new HashSet<Guid>();
        for (var k = 0; k < parts.Count; k++)
        {
            var part = parts[k];
            var line = BuildLine(invoice, part, calc.Lines[k], rates[part.Product.Id], settings, place.Place);
            invoice.Lines.Add(line);
            if (rates[line.ProductId] is { HsnWarning: true, HsnWarningMessage: { } hsnMessage } && warnedProducts.Add(line.ProductId))
            {
                warnings.Add(new SaleWarning($"lines[{part.Index}].hsnCode", hsnMessage));
            }

            await ApplySaleLineToStockAsync(line, part.Draws, stockItems[(locationId, line.ProductId)], invoiceNo, createdByUserId, ct);

            if (line.AboveMrp)
            {
                // One audit event per above-MRP line: who sold what above its MRP and why.
                AuditLog.Append(db, createdByUserId, null, MrpAuditActions.SalesAboveMrp, AuditTargets.SalesInvoice, invoice.Id, line.AboveMrpReason, null, new
                {
                    invoiceNo,
                    line = part.Index,
                    lineId = line.Id,
                    productId = line.ProductId,
                    product = line.ProductName,
                    unit = line.UnitCode,
                    mrp = line.Mrp,
                    checkUnitPrice = line.MrpCheckUnitPrice,
                    qty = line.Qty,
                });
            }
        }

        // Header (BR20, BR21): sums of the rounded lines; the grand total is the sum of the line totals (the old Subtotal - Discount + Tax identity breaks for
        // tax-inclusive lines).
        invoice.Subtotal = calc.Subtotal;
        invoice.TaxTotal = invoice.Lines.Sum(l => l.TaxAmount);
        invoice.DiscountTotal = invoice.Lines.Sum(l => l.Discount + l.BillDiscountShare);
        invoice.TaxableTotal = invoice.Lines.Sum(l => l.TaxableValue);
        invoice.BillDiscountAmount = invoice.Lines.Sum(l => l.BillDiscountShare);
        invoice.BillCharges = invoice.Lines.Sum(l => l.BillChargeShare);
        invoice.GrandTotal = invoice.Lines.Sum(l => l.LineTotal);
        invoice.PlaceOfSupply = place.Place;
        // The buyer's state when the buyer is in the same country, else the seller's own (walk-in, customer without state). A buyer in another country has no GST
        // state here (T31c): the supply is inter-state and the state stays empty.
        var abroad = customer.CountryId is { } customerCountry && customerCountry != place.CountryId;
        invoice.PlaceOfSupplyStateId = abroad ? null : place.PartyStateId ?? place.OwnStateId;
        invoice.SellerStateId = place.OwnStateId;
        invoice.PartyTaxStatus = PartyTaxStatus.Unspecified;
        invoice.Warnings = warnings;

        // Cash tendered above the total is change handed back, not money received against the invoice. UPI, card and bank transfer have no change.
        if (FinancialAccountRules.RequiresBankAccount(input.PaymentMethod) && input.PaidAmount > invoice.GrandTotal)
        {
            throw new DomainValidationException("PaidAmount", $"A {FinancialAccountRules.MethodLabel(input.PaymentMethod)} payment cannot be more than the invoice total.");
        }
        var received = Math.Min(input.PaidAmount, invoice.GrandTotal);
        if (received > 0)
        {
            var payment = await RecordPaymentAsync(invoice, received, input.PaymentMethod, input.InvoiceDate, createdByUserId, input.AccountId, details.Extras, ct);
            if (details.ClaimedUtr is not null) await PaymentReferences.ClaimAsync(db, payment, input.PaymentMethod, details.ClaimedUtr, ct);
        }

        db.SalesInvoices.Add(invoice);
        Idempotency.Record(db, createdByUserId, Idempotency.Sale, input.IdempotencyKey, invoice.Id);
        await PaymentReferences.SaveAsync(db, ct, input.PaymentMethod);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return invoice;
    }

    // Sales.BillDiscount at the working branch (or company-wide). Fail closed without a permission service.
    private async Task<bool> CanGiveBillDiscountAsync(Guid branchId, CancellationToken ct)
    {
        if (permissions is null) return false;
        var set = await permissions.GetCurrentAsync(ct);
        return set.HasCompanyLevel("Sales.BillDiscount") || set.HasAtBranch("Sales.BillDiscount", branchId);
    }

    public async Task<SalesInvoice?> AddPaymentAsync(Guid salesInvoiceId, AddSalePaymentInput input, Guid receivedByUserId, CancellationToken ct = default)
    {
        await using var transaction = await BeginAsync(ct);
        var invoice = await LockInvoiceAsync(salesInvoiceId, ct);
        if (invoice is null) return null;

        if (invoice.Status == SalesStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This sale is cancelled and cannot receive payments.");
        }

        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
        // UPI-D14 / CB-D2 / CB-D4: UPI, card and bank transfer payments need a Bank-kind account and their proof; a UTR is claimed below under the advisory lock.
        var details = await ValidateReceivedPaymentAsync(input.PaymentMethod, input.AccountId, invoice.BranchId, input.Utr, input.Reference, input.CardLast4,
            input.CardNetwork, input.ReceivedOn, invoice.InvoiceDate, ct);

        var due = invoice.DueAmount;
        if (due <= 0)
        {
            throw new DomainValidationException("Amount", "This invoice is already fully paid.");
        }
        if (input.Amount <= 0)
        {
            throw new DomainValidationException("Amount", "Payment amount must be greater than zero.");
        }
        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount");
        if (input.ExpectedDue != due)
        {
            throw new DomainValidationException("ExpectedDue", $"The amount due has changed to {due:F2}. Reload the invoice and try again.");
        }
        if (input.Amount > due)
        {
            throw new DomainValidationException("Amount", $"Payment cannot exceed the outstanding due of {due:F2}.");
        }

        var payment = await RecordPaymentAsync(invoice, input.Amount, input.PaymentMethod, await clock.TodayAsync(invoice.BranchId, ct), receivedByUserId, input.AccountId, details.Extras, ct);
        if (details.ClaimedUtr is not null) await PaymentReferences.ClaimAsync(db, payment, input.PaymentMethod, details.ClaimedUtr, ct);

        await PaymentReferences.SaveAsync(db, ct, input.PaymentMethod);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return invoice;
    }

    /// <summary>What a received payment carries beyond the common fields, and the UTR to claim (UPI, bank transfer) once the amount checks pass.</summary>
    private sealed record ReceivedPayment(PaymentExtras? Extras, string? ClaimedUtr);

    // Validation order (CB contract): AccountId, then Reference / Utr, then CardLast4, CardNetwork, ReceivedOn. Fields a method does not use are ignored (UPI-D22).
    private async Task<ReceivedPayment> ValidateReceivedPaymentAsync(
        PaymentMethod method, Guid? accountId, Guid? branchId, string? utr, string? reference, string? cardLast4, CardNetwork? cardNetwork,
        DateOnly? receivedOn, DateOnly invoiceDate, CancellationToken ct)
    {
        switch (method)
        {
            case PaymentMethod.Upi:
            {
                await FinancialAccountRules.LoadBankAccountAsync(db, method, accountId, branchId, requireVpa: false, ct);
                var value = PaymentReferences.NormalizeUtr(utr);
                return new ReceivedPayment(new PaymentExtras(value, PaymentProvider.Manual), value);
            }
            case PaymentMethod.BankTransfer:
            {
                await FinancialAccountRules.LoadBankAccountAsync(db, method, accountId, branchId, requireVpa: false, ct);
                var value = PaymentReferences.NormalizeBankUtr(utr);
                var received = PaymentReferences.NormalizeReceivedOn(receivedOn, invoiceDate, await clock.TodayAsync(branchId, ct));
                return new ReceivedPayment(new PaymentExtras(value, PaymentProvider.Manual, ReceivedOn: received), value);
            }
            case PaymentMethod.Card:
            {
                await FinancialAccountRules.LoadBankAccountAsync(db, method, accountId, branchId, requireVpa: false, ct);
                var value = PaymentReferences.NormalizeCardReference(reference);
                var last4 = PaymentReferences.NormalizeCardLast4(cardLast4);
                if (cardNetwork is { } network && !Enum.IsDefined(network))
                {
                    throw new DomainValidationException("CardNetwork", "Select a valid card network.");
                }
                // Card references are not unique (CB-D6): nothing is claimed.
                return new ReceivedPayment(new PaymentExtras(value, PaymentProvider.Manual, CardLast4: last4, CardNetwork: cardNetwork), null);
            }
            default:
                await FinancialAccountRules.EnsureUsableAsync(db, accountId, branchId, ct);
                return new ReceivedPayment(null, null);
        }
    }

    // FOR UPDATE serialises concurrent money operations on the same invoice, so the due or refundable amount they
    // are checked against cannot go stale between the read and the save. The in-memory test provider has neither
    // transactions nor row locks, hence the relational check.
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginAsync(CancellationToken ct) =>
        db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;

    private Task<SalesInvoice?> LockInvoiceAsync(Guid salesInvoiceId, CancellationToken ct) =>
        SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);

    // The one place money is recorded against an invoice (shared with the UPI attempt service): see SalesPaymentLedger.
    private Task<SalesPayment> RecordEntryAsync(
        SalesInvoice invoice, PaymentEntryKind kind, decimal amount, PaymentMethod method, DateOnly date, Guid userId,
        Guid? accountId, string? reason, Guid? reversesPaymentId, Guid? salesReturnId, PaymentExtras? extras, CancellationToken ct) =>
        SalesPaymentLedger.RecordEntryAsync(db, invoice, kind, amount, method, date, userId, accountId, reason, reversesPaymentId, salesReturnId, extras, ct);

    private Task<SalesPayment> RecordPaymentAsync(SalesInvoice invoice, decimal amount, PaymentMethod method, DateOnly paymentDate, Guid userId, Guid? accountId, PaymentExtras? extras, CancellationToken ct) =>
        RecordEntryAsync(invoice, PaymentEntryKind.Payment, amount, method, paymentDate, userId, accountId, null, null, null, extras, ct);

    public async Task<SalesInvoice?> AddRefundAsync(Guid salesInvoiceId, AddSaleRefundInput input, Guid userId, CancellationToken ct = default)
    {
        await using var transaction = await BeginAsync(ct);
        var invoice = await LockInvoiceAsync(salesInvoiceId, ct);
        if (invoice is null) return null;

        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
        await FinancialAccountRules.EnsureRefundAccountAsync(db, input.PaymentMethod, input.AccountId, invoice.BranchId, ct);
        if (input.SalesReturnId is { } returnId
            && !await db.SalesReturns.AnyAsync(r => r.Id == returnId && r.SalesInvoiceId == invoice.Id, ct))
        {
            throw new DomainValidationException("SalesReturnId", "Select a return that belongs to this sale.");
        }

        var reference = PaymentReferences.NormalizeRefundReference(input.Reference);
        ValidateRefund(invoice, input.Amount, input.ExpectedRefundable);
        await RecordEntryAsync(invoice, PaymentEntryKind.Refund, input.Amount, input.PaymentMethod, await clock.TodayAsync(invoice.BranchId, ct),
            userId, input.AccountId, input.Reason, null, input.SalesReturnId, reference is null ? null : new PaymentExtras(reference), ct);

        await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "AccountId", ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return invoice;
    }

    private static void ValidateRefund(SalesInvoice invoice, decimal amount, decimal? expectedRefundable)
    {
        PaymentReferences.EnsureAmountDecimals(amount, "Amount");
        var refundable = invoice.RefundableAmount;
        if (refundable <= 0)
        {
            throw new DomainValidationException("Amount", "There is nothing to refund on this invoice.");
        }
        if (amount <= 0)
        {
            throw new DomainValidationException("Amount", "Refund amount must be greater than zero.");
        }
        if (expectedRefundable is { } expected && expected != refundable)
        {
            throw new DomainValidationException("ExpectedRefundable", $"The refundable amount has changed to {refundable:F2}. Reload the invoice and try again.");
        }
        if (amount > refundable)
        {
            throw new DomainValidationException("Amount", $"Refund cannot exceed the refundable amount of {refundable:F2}.");
        }
    }

    public async Task<SalesInvoice?> ReversePaymentAsync(Guid salesInvoiceId, Guid paymentId, ReversePaymentInput input, Guid userId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        await using var transaction = await BeginAsync(ct);
        var invoice = await LockInvoiceAsync(salesInvoiceId, ct);
        if (invoice is null) return null;
        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);

        var payment = await db.SalesPayments.SingleOrDefaultAsync(p => p.Id == paymentId && p.SalesInvoiceId == invoice.Id, ct)
            ?? throw new DomainValidationException("PaymentId", "Payment not found on this invoice.");
        if (payment.Kind != PaymentEntryKind.Payment)
        {
            throw new DomainValidationException("PaymentId", "Only a payment can be reversed.");
        }
        if (await db.SalesPayments.AnyAsync(p => p.ReversesPaymentId == payment.Id, ct))
        {
            throw new DomainValidationException("PaymentId", "This payment has already been reversed.");
        }
        if (payment.GatewayPaymentId is not null)
        {
            // Payment gateway: the money went through the gateway, so it goes back through the gateway (PG-D6): POST /sales/{id}/gateway-refunds, purpose PaymentReversal.
            throw new DomainValidationException("PaymentId", "This payment was received through the payment gateway. Use a gateway refund to reverse it.");
        }
        if (invoice.PaidAmount < payment.Amount)
        {
            throw new DomainValidationException("PaymentId", "This payment can't be reversed because part of it has since been refunded.");
        }

        // The reversal goes back through the same account the payment came in through.
        var accountId = await db.FinancialTransactions.Where(t => t.SalesPaymentId == payment.Id).Select(t => t.AccountId).SingleOrDefaultAsync(ct);
        var reversal = await RecordEntryAsync(invoice, PaymentEntryKind.Reversal, payment.Amount, payment.PaymentMethod, await clock.TodayAsync(invoice.BranchId, ct),
            userId, accountId, input.Reason, payment.Id, null, null, ct);
        // The reversal frees the payment's UTR (UPI-D3).
        await PaymentReferences.ReleaseAsync(db, payment, reversal, ct);

        await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "PaymentId", ct);
        AiAssistAudit.Append(db, userId, null, input.AiAssistedFields, AuditTargets.SalesPayment, reversal.Id, _ => reversal.Reason);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return invoice;
    }

    public async Task<SalesReturn> CreateReturnAsync(CreateSaleReturnInput input, Guid userId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        if (input.Lines.Count == 0)
        {
            throw new DomainValidationException("Lines", "Choose at least one item to return.");
        }
        if (input.Lines.Select(l => l.SalesInvoiceLineId).Distinct().Count() != input.Lines.Count)
        {
            throw new DomainValidationException("Lines", "Each item can only be listed once.");
        }
        if (input.ReturnDate > (await clock.TodayAsync(null, ct)).AddDays(1)) // one day of grace, as before; based on the business date (#80)
        {
            throw new DomainValidationException("ReturnDate", "Return date cannot be in the future.");
        }

        await using var transaction = await BeginAsync(ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.SalesReturn, input.IdempotencyKey, ct) is { } existingReturnId)
        {
            var replayed = await db.SalesReturns.Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == existingReturnId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
            // A key reused for another sale must not answer with an unrelated return (no refund would happen for this one).
            if (replayed.SalesInvoiceId != input.SalesInvoiceId)
            {
                throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for a return against a different sale. Use a new key.");
            }
            return replayed;
        }

        var invoice = await LockInvoiceAsync(input.SalesInvoiceId, ct)
            ?? throw new DomainValidationException("SalesInvoiceId", "Select a valid sale.");
        if (invoice.Status == SalesStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This sale is cancelled, so nothing can be returned against it.");
        }
        if (input.ReturnDate < invoice.InvoiceDate)
        {
            throw new DomainValidationException("ReturnDate", "Return date cannot be before the sale date.");
        }

        // The return belongs to the branch of the sale (goods go back where they were sold).
        var returnBranch = await BranchRules.ResolveReturnBranchAsync(db, invoice.BranchId, ct);

        // Lock the stock rows before reading the batches the goods go back into.
        var lineProductIds = await db.SalesInvoiceLines.Where(l => l.SalesInvoiceId == invoice.Id).Select(l => l.ProductId).ToListAsync(ct);
        // Lock order: SalesInvoices (above) -> Products KEY SHARE -> StockItems. The return reads the factor of a unit
        // that history may not yet reference, so a concurrent product-unit edit must wait until this commits.
        await StockLocks.LockProductsKeyShareAsync(db, lineProductIds, ct);
        // Phase 10 D1: goods go back to the location the sale issued from while it is active and still the invoice branch's;
        // a vehicle that is inactive or reassigned falls back to the invoice branch's store. Resolved before the lock for an
        // early failure; both candidates (invoice location, branch store) are locked in id order, then it is re-resolved under
        // the lock, so the answer cannot change before commit and the chosen row is always one we hold.
        await StockLocationRules.ResolveRestockAsync(db, invoice, false, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, await StockLocationRules.RestockCandidatesAsync(db, invoice, false, ct), ct);
        var locationId = await StockLocationRules.ResolveRestockAsync(db, invoice, false, ct);
        var stockItems = await StockLocks.EnsureAndLockStockItemsAsync(db, lineProductIds.Select(id => (locationId, id)), ct);
        var lines = await db.SalesInvoiceLines
            .Include(l => l.Product).ThenInclude(p => p.BaseUnit).Include(l => l.Tax).Include(l => l.Taxes)
            .Include(l => l.BatchConsumptions).ThenInclude(c => c.PurchaseBatch)
            .Where(l => l.SalesInvoiceId == invoice.Id).ToListAsync(ct);
        var priorReturns = await db.SalesReturnLines.Include(r => r.Taxes)
            .Where(r => r.SalesInvoiceLine.SalesInvoiceId == invoice.Id).ToListAsync(ct);
        var productUnits = await db.ProductUnits.Include(u => u.Unit)
            .Where(u => lineProductIds.Contains(u.ProductId)).ToListAsync(ct);
        var precision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;

        var salesReturn = new SalesReturn
        {
            Id = Guid.NewGuid(),
            ReturnNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.SalesReturn, returnBranch, ct),
            BranchId = returnBranch.Id,
            StockLocationId = locationId,
            SalesInvoiceId = invoice.Id,
            ReturnDate = input.ReturnDate,
            Reason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim(),
            CreatedByUserId = userId,
        };

        foreach (var requested in input.Lines)
        {
            var line = lines.SingleOrDefault(l => l.Id == requested.SalesInvoiceLineId)
                ?? throw new DomainValidationException("Lines", "One of the items does not belong to this sale.");

            var baseUnit = line.Product.BaseUnit;

            // The return unit: the line's own unit (even if deactivated since) or any active unit of the product.
            // The sellable flag does not apply - a return reverses goods that were physically sold.
            var unitId = requested.ProductUnitId ?? line.ProductUnitId;
            var productUnit = productUnits.SingleOrDefault(u => u.Id == unitId)
                ?? throw new DomainValidationException("Lines", "Select a valid unit.");
            if (productUnit.ProductId != line.ProductId)
            {
                throw new DomainValidationException("Lines", $"The selected unit does not belong to {line.Product.Name}.");
            }
            var unitDisplay = productUnit.Label ?? productUnit.Unit.Name;
            if (!productUnit.IsActive && productUnit.Id != line.ProductUnitId)
            {
                throw new DomainValidationException("Lines", $"{unitDisplay} is no longer active.");
            }

            var qty = requested.Qty;
            if (qty <= 0)
            {
                throw new DomainValidationException("Lines", $"Quantity for {line.Product.Name} must be greater than zero.");
            }
            StockQuantity.EnsureEnteredDecimals(qty, productUnit.Unit.DecimalPlaces, unitDisplay, "Lines");

            var baseQty = qty * productUnit.ConversionFactorToBase;
            StockQuantity.EnsureStorable(baseQty, "Lines");
            StockQuantity.EnsureWithinBaseDecimals(qty, productUnit.Unit.ShortCode, baseQty, baseUnit, "Lines");

            var prior = priorReturns.Where(r => r.SalesInvoiceLineId == line.Id).ToList();
            var returnableBase = line.BaseQty - prior.Sum(r => r.BaseQty);
            if (baseQty > returnableBase)
            {
                throw new DomainValidationException("Lines", $"Only {StockQuantity.Format(returnableBase)} {baseUnit.ShortCode} of {line.Product.Name} can still be returned.");
            }

            // Returning whatever is left takes the exact remainder, so per-line rounding can never leave a stray
            // paisa of credit unissued (or issue one too many) once an item is fully returned. Credit is prorated
            // by base quantity, so returns in different units of the same line add up. Every tax row of the original is
            // reversed on its own (BR25, TaxReversal) and the return line's tax is the sum of the returned rows (DQ-TP2-4).
            // A line without rows (history that missed the catch-up) reverses as the one legacy row it would have had.
            var taxable = TaxReversal.Share(line.TaxableValue, prior.Sum(r => r.TaxableValue), baseQty, returnableBase, line.BaseQty, precision);
            var originalRows = OriginalRows(line);
            var rows = TaxReversal.ReverseRows(originalRows, PriorRows(prior, originalRows, line.Taxes.Count == 0), baseQty, returnableBase, line.BaseQty, precision);
            var tax = rows.Sum(r => r.TaxAmount);

            // Put the goods back into the batches they were sold from, oldest first.
            var remaining = baseQty;
            decimal costRestored = 0;
            foreach (var consumption in line.BatchConsumptions.OrderBy(c => c.PurchaseBatch.CreatedAt).ThenBy(c => c.PurchaseBatch.BatchSequence))
            {
                if (remaining <= 0) break;
                var alloc = Math.Min(remaining, consumption.QtyBaseUnits - consumption.ReturnedQtyBaseUnits);
                if (alloc <= 0) continue;

                consumption.ReturnedQtyBaseUnits += alloc;
                await StockPosting.RestoreAsync(db, stockItems[(locationId, line.ProductId)], consumption.PurchaseBatch, alloc, ct);
                costRestored += alloc * consumption.UnitCost;
                remaining -= alloc;

                // R3c (DQ4): stock goes back at today's batch cost. If a landed-cost adjustment moved that cost after the sale, the gap is the cost the returned units would be
                // counted twice for (once in inventory value, once in the variance recorded for the units sold before the re-cost): a negative variance of qty x (current - sold cost).
                var costGap = StockCost.Money(alloc * (consumption.PurchaseBatch.UnitCost - consumption.UnitCost));
                if (costGap != 0m)
                {
                    db.CostVariances.Add(new CostVariance
                    {
                        Id = Guid.NewGuid(),
                        BranchId = returnBranch.Id,
                        ProductId = line.ProductId,
                        PurchaseBatchId = consumption.PurchaseBatchId,
                        SourceType = CostVarianceSourceType.SalesReturn,
                        SourceId = salesReturn.Id,
                        SourceNo = salesReturn.ReturnNo,
                        BaseQty = alloc,
                        Amount = -costGap,
                        UserId = userId,
                    });
                }
            }
            if (remaining > 0)
            {
                throw new InvalidOperationException($"Sale line {line.Id} has fewer consumed batches than the quantity being returned.");
            }

            var returnLine = new SalesReturnLine
            {
                Id = Guid.NewGuid(),
                SalesReturnId = salesReturn.Id,
                SalesInvoiceLineId = line.Id,
                ProductId = line.ProductId,
                ProductUnitId = productUnit.Id,
                UnitId = productUnit.UnitId,
                UnitCode = productUnit.Unit.ShortCode,
                ConversionFactorToBase = productUnit.ConversionFactorToBase,
                Qty = qty,
                BaseQty = baseQty,
                // R3a (E1): the sold line's MRP in the unit being returned; no MRP check on a return.
                Mrp = line.Mrp is { } soldMrp && MrpRules.Truncate4(soldMrp * productUnit.ConversionFactorToBase / line.ConversionFactorToBase) is > 0 and var returnedMrp ? returnedMrp : null,
                TaxableValue = taxable,
                TaxAmount = tax,
                LineTotal = taxable + tax,
                CostRestored = StockCost.Money(costRestored),
                TaxProfileId = line.TaxProfileId,
                TaxProfileVersionId = line.TaxProfileVersionId,
                PlaceOfSupply = line.PlaceOfSupply,
            };
            foreach (var row in rows)
            {
                var source = line.Taxes.FirstOrDefault(t => TaxReversal.RowKey(t.TaxComponentId, t.ComponentCode) == TaxReversal.RowKey(row.ComponentId, row.Code));
                var legacy = row.ComponentId is null && source?.Treatment is null && rows.Count == 1; // the one legacy row keeps the id the SQL catch-up gives it
                returnLine.Taxes.Add(new SalesReturnLineTax
                {
                    Id = legacy ? TaxSeedData.LegacyLineTaxId(returnLine.Id) : Guid.NewGuid(),
                    SalesReturnLineId = returnLine.Id,
                    TaxComponentId = row.ComponentId,
                    ComponentCode = row.Code,
                    Kind = row.Kind,
                    Method = row.Method,
                    RatePercent = row.RatePercent,
                    AmountPerBaseUnit = row.AmountPerBaseUnit,
                    BaseAmount = row.BaseAmount,
                    TaxAmount = row.TaxAmount,
                    Treatment = source?.Treatment,
                });
            }
            salesReturn.Lines.Add(returnLine);
            priorReturns.Add(returnLine);
            salesReturn.TaxableTotal += taxable;
            salesReturn.TaxTotal += tax;

            db.StockMovements.Add(MovementSnapshot.Apply(new StockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = line.ProductId,
                StockLocationId = locationId,
                Type = StockMovementType.SaleReturn,
                QuantityBaseUnits = baseQty,
                ReferenceType = "SalesReturn",
                ReferenceId = salesReturn.Id,
                ReferenceNo = salesReturn.ReturnNo,
                UserId = userId,
                Notes = $"Returned from {invoice.InvoiceNo}",
            }, returnLine.ProductUnitId, returnLine.UnitCode, returnLine.ConversionFactorToBase, returnLine.Qty));
        }

        salesReturn.Total = salesReturn.TaxableTotal + salesReturn.TaxTotal;
        invoice.ReturnedAmount += salesReturn.Total;
        db.SalesReturns.Add(salesReturn);
        Idempotency.Record(db, userId, Idempotency.SalesReturn, input.IdempotencyKey, salesReturn.Id);

        if (input.Refund is { GatewayPaymentId: not null } gatewayRefund)
        {
            // PG-D26: the return commits first; the refund is requested through the gateway afterwards (the local entry is booked when the gateway accepts it).
            ValidateRefund(invoice, gatewayRefund.Amount, null);
            var gateway = await db.GatewayPayments.AsNoTracking().SingleOrDefaultAsync(g => g.Id == gatewayRefund.GatewayPaymentId && g.SalesInvoiceId == invoice.Id, ct)
                ?? throw new DomainValidationException("GatewayPaymentId", "Select a gateway payment of this sale.");
            if (gatewayRefund.Amount > gateway.AppliedAmount - (gateway.RefundedAmount - gateway.ExcessRefundedAmount))
            {
                throw new DomainValidationException("Amount", "The amount is more than what can still be refunded through this gateway payment.");
            }
        }
        else if (input.Refund is { } refund)
        {
            await FinancialAccountRules.EnsureRefundAccountAsync(db, refund.PaymentMethod, refund.AccountId, invoice.BranchId, ct);
            var refundReference = PaymentReferences.NormalizeRefundReference(refund.Reference);
            ValidateRefund(invoice, refund.Amount, null);
            await RecordEntryAsync(invoice, PaymentEntryKind.Refund, refund.Amount, refund.PaymentMethod, input.ReturnDate,
                userId, refund.AccountId, refund.Reason, null, salesReturn.Id, refundReference is null ? null : new PaymentExtras(refundReference), ct);
        }

        await GatewayLifecycle.CancelOpenForInvoiceAsync(db, invoice.Id, userId, ct); // open gateway QRs and links of a returned sale are cancelled
        await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "AccountId", ct);
        AiAssistAudit.Append(db, userId, null, input.AiAssistedFields, AuditTargets.SalesReturn, salesReturn.Id, _ => salesReturn.Reason);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return salesReturn;
    }

    public async Task CancelSaleAsync(Guid salesInvoiceId, Guid cancelledByUserId, CancellationToken ct = default)
    {
        await using var transaction = await BeginAsync(ct);
        var locked = await LockInvoiceAsync(salesInvoiceId, ct) ?? throw new DomainValidationException("Id", "Sale not found.");
        BranchRules.EnsureCanAccessDocument(db, locked.BranchId);
        // Phase 10 D1: a cancellation is an exact undo at the sale's own location; no fallback. Re-resolved under the lock.
        await StockLocationRules.ResolveRestockAsync(db, locked, true, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [locked.StockLocationId], ct);
        var locationId = await StockLocationRules.ResolveRestockAsync(db, locked, true, ct);
        var stockItems = await StockLocks.EnsureAndLockStockItemsAsync(db,
            (await db.SalesInvoiceLines.Where(l => l.SalesInvoiceId == salesInvoiceId).Select(l => l.ProductId).ToListAsync(ct)).Select(id => (locationId, id)), ct);

        var invoice = await db.SalesInvoices
            .Include(i => i.Lines).ThenInclude(l => l.BatchConsumptions).ThenInclude(c => c.PurchaseBatch)
            .SingleAsync(i => i.Id == salesInvoiceId, ct);

        if (invoice.Status == SalesStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This sale has already been cancelled.");
        }
        if (await db.SalesReturns.AnyAsync(r => r.SalesInvoiceId == invoice.Id, ct))
        {
            throw new DomainValidationException("Status", "Cannot cancel — items from this sale have been returned.");
        }

        foreach (var line in invoice.Lines)
        {
            foreach (var consumption in line.BatchConsumptions)
            {
                await StockPosting.RestoreAsync(db, stockItems[(locationId, line.ProductId)], consumption.PurchaseBatch, consumption.QtyBaseUnits, ct);

                // R3c: same double-count guard as a sales return - stock returns at the batch's current cost, so units sold before a re-cost get the gap back as a negative variance.
                var costGap = StockCost.Money(consumption.QtyBaseUnits * (consumption.PurchaseBatch.UnitCost - consumption.UnitCost));
                if (costGap != 0m)
                {
                    db.CostVariances.Add(new CostVariance
                    {
                        Id = Guid.NewGuid(),
                        BranchId = invoice.BranchId,
                        ProductId = line.ProductId,
                        PurchaseBatchId = consumption.PurchaseBatchId,
                        SourceType = CostVarianceSourceType.SaleCancellation,
                        SourceId = invoice.Id,
                        SourceNo = invoice.InvoiceNo,
                        BaseQty = consumption.QtyBaseUnits,
                        Amount = -costGap,
                        UserId = cancelledByUserId,
                    });
                }
            }

            // One ledger row per sales line (mixed units on one invoice need each line's own unit snapshot).
            db.StockMovements.Add(MovementSnapshot.Apply(new StockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = line.ProductId,
                StockLocationId = locationId,
                Type = StockMovementType.SaleCancellation,
                QuantityBaseUnits = line.BaseQty,
                ReferenceType = "SalesInvoice",
                ReferenceId = invoice.Id,
                ReferenceNo = invoice.InvoiceNo,
                UserId = cancelledByUserId,
                Notes = "Sale cancelled",
            }, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, line.Qty));
        }

        invoice.Status = SalesStatus.Cancelled;
        invoice.CancelledAt = DateTimeOffset.UtcNow;
        invoice.CancelledByUserId = cancelledByUserId;
        await GatewayLifecycle.CancelOpenForInvoiceAsync(db, invoice.Id, cancelledByUserId, ct); // open gateway QRs and links are cancelled; later money becomes excess

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    // A tax row as the reversal helper reads it.
    private static TaxRowResult ToRow(LineTaxBase t) => new(
        t.TaxComponentId, t.ComponentCode, t.Kind, t.Method, t.RatePercent, t.AmountPerBaseUnit, t.BaseAmount, t.TaxAmount);

    // The rows of a sales line to reverse. A line without rows reverses as the one legacy row it would have had (named after its tax).
    private static IReadOnlyList<TaxRowResult> OriginalRows(SalesInvoiceLine line) =>
        line.Taxes.Count > 0
            ? line.Taxes.Select(ToRow).ToList()
            : [new TaxRowResult(null, line.Tax.Name.Length > 60 ? line.Tax.Name[..60] : line.Tax.Name, TaxComponentKind.Other, TaxCalculationMethod.Percent, line.TaxRatePercent, null, line.TaxableValue, line.TaxAmount)];

    // The rows already returned against a line. When the original has no rows, an earlier return has none either (or only a legacy one), so each is read as the
    // legacy row under the original's synthetic key from its own figures.
    private static IReadOnlyList<TaxRowResult> PriorRows(IEnumerable<SalesReturnLine> prior, IReadOnlyList<TaxRowResult> originalRows, bool syntheticOriginal) =>
        prior.SelectMany(r => syntheticOriginal
                ? [originalRows[0] with { BaseAmount = r.TaxableValue, TaxAmount = r.TaxAmount }]
                : r.Taxes.Select(ToRow))
            .ToList();

    /// <summary>A line whose product, unit, quantity and price were checked (nothing calculated yet). R3a: <see cref="Index"/> is the line's position in the request (errors use it); a split part keeps it. <see cref="ListPrice"/> is null for a line priced from the MRP or by hand.</summary>
    private sealed record PreparedLine(int Index, SaleLineInput Input, Product Product, ProductUnit Unit, decimal BaseQty, decimal? ListPrice)
    {
        public SalesLinePriceSource PriceSource { get; init; } = SalesLinePriceSource.List;
        /// <summary>R3b: the level whose list row supplied <see cref="ListPrice"/> and its scope; null with no list price.</summary>
        public PriceLevel? PriceLevelUsed { get; init; }
        public PriceScope? PriceScope { get; init; }
        /// <summary>R3b: the price the same chain gives at the customer's default level (the cheaper-level check); null when none.</summary>
        public decimal? DefaultLevelListPrice { get; init; }
        public IReadOnlyList<BatchAllocator.PlannedDraw> Draws { get; init; } = [];
        public MrpValue? Mrp { get; init; }
        public decimal? CheckUnitPrice { get; init; }
        public bool AboveMrp { get; init; }
        public string? AboveMrpReasonText { get; init; }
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
    private async Task<PreparedLine> PrepareLineAsync(int index, SaleLineInput input, bool canOverridePrice, int precision, Guid branchId, PriceLevel level, PriceLevel defaultLevel, CancellationToken ct)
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

        var product = await db.Products.Include(p => p.BaseUnit).SingleOrDefaultAsync(p => p.Id == input.ProductId, ct);
        if (product is null)
        {
            Fail("productId", "Select a valid product.");
            throw new DomainValidationException(errors);
        }
        if (!product.IsActive) Fail("productId", $"{product.Name} is inactive.");

        var productUnit = await db.ProductUnits.Include(u => u.Unit).SingleOrDefaultAsync(u => u.Id == input.ProductUnitId, ct);
        if (productUnit is null)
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
        var openRows = (await PriceResolver.LoadOpenAsync(db, [productUnit.Id], branchId, ct)).GetValueOrDefault(productUnit.Id) ?? [];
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
    private static TaxDocumentResult Calculate(
        decimal? billDiscountPercent, decimal? billDiscountAmount, decimal billCharges, string discountField, PlaceOfSupplyResolution place,
        IReadOnlyDictionary<Guid, ResolvedLineRates> rates, IReadOnlyList<PreparedLine> lines, BusinessSettings settings, int precision)
    {
        var calcLines = lines.Select(l => new TaxCalcLine(
            l.Input.Qty, l.BaseQty, l.Input.UnitPrice, l.Input.Discount, 0m, SalesTaxRules.PriceIncludesTax(l.Product, settings), rates[l.Product.Id].Rates)).ToList();
        try
        {
            return TaxCalculator.Calculate(new TaxCalcDocument(
                precision, place.Place, PartyTaxStatus.Unspecified, billDiscountPercent, billDiscountAmount, billCharges, calcLines));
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

    private static SalesInvoiceLine BuildLine(
        SalesInvoice invoice, PreparedLine prepared, TaxLineResult calc, ResolvedLineRates rates, BusinessSettings settings, PlaceOfSupply place)
    {
        var lineId = Guid.NewGuid();
        var line = new SalesInvoiceLine
        {
            Id = lineId,
            SalesInvoiceId = invoice.Id,
            ProductId = prepared.Product.Id,
            ProductName = prepared.Product.Name, // PD-D29: frozen display name
            ProductUnitId = prepared.Unit.Id,
            UnitId = prepared.Unit.UnitId,
            UnitCode = prepared.Unit.Unit.ShortCode,
            Qty = prepared.Input.Qty,
            ConversionFactorToBase = prepared.Unit.ConversionFactorToBase,
            BaseQty = prepared.BaseQty,
            UnitPrice = prepared.Input.UnitPrice,
            ListUnitPrice = prepared.ListPrice,
            PriceOverridden = prepared.ListPrice is { } listPrice && prepared.Input.UnitPrice != listPrice,
            PriceSource = prepared.PriceSource,
            PriceLevel = prepared.ListPrice is null ? null : prepared.PriceLevelUsed,
            PriceScope = prepared.ListPrice is null ? null : prepared.PriceScope,
            Mrp = prepared.Mrp?.Snapshot,
            MrpCheckUnitPrice = prepared.Mrp is null ? null : prepared.CheckUnitPrice,
            AboveMrp = prepared.AboveMrp,
            AboveMrpReason = prepared.AboveMrp ? prepared.AboveMrpReasonText : null,
            TaxId = rates.MirrorTaxId, // the sales profile's mirror tax: keeps the older builds and the T25 "used version" check working
            TaxRatePercent = calc.TaxRatePercent,
            Discount = calc.LineDiscount, // FI-D24: rounded like the invoice DiscountTotal
            TaxableValue = calc.Taxable,
            TaxAmount = calc.TaxTotal,
            LineTotal = calc.LineTotal,
            TaxProfileId = rates.Rates.ProfileId,
            TaxProfileVersionId = rates.Rates.VersionId,
            PlaceOfSupply = place,
            HsnCode = rates.HsnCode,
            PriceIncludesTax = calc.PriceIncludesTax,
            BillDiscountShare = calc.BillDiscountShare,
            BillChargeShare = calc.BillChargeShare,
        };
        foreach (var r in calc.Rows)
        {
            line.Taxes.Add(new SalesInvoiceLineTax
            {
                Id = Guid.NewGuid(),
                SalesInvoiceLineId = lineId,
                TaxComponentId = r.ComponentId,
                ComponentCode = r.Code,
                Kind = r.Kind,
                Method = r.Method,
                RatePercent = r.RatePercent,
                AmountPerBaseUnit = r.AmountPerBaseUnit,
                BaseAmount = r.BaseAmount, // a per-unit row's base amount is the base quantity, not money (DQ-TP2-6)
                TaxAmount = r.TaxAmount,
                Treatment = rates.Rates.Treatment,
            });
        }
        return line;
    }

    private async Task ApplySaleLineToStockAsync(SalesInvoiceLine line, IReadOnlyList<BatchAllocator.PlannedDraw> draws, StockItem stockItem, string invoiceNo, Guid userId, CancellationToken ct)
    {
        // R3a: consumption is exactly the plan the line's MRP split was built from. Stock on hand and batch remainders are kept in step.
        var allocations = await StockPosting.IssuePlannedAsync(stockItem, draws);

        var costConsumed = 0m;
        foreach (var allocation in allocations)
        {
            costConsumed += allocation.QtyBaseUnits * allocation.UnitCost;
            line.BatchConsumptions.Add(new SalesInvoiceLineBatchConsumption
            {
                Id = Guid.NewGuid(),
                SalesInvoiceLineId = line.Id,
                PurchaseBatchId = allocation.Batch.Id,
                QtyBaseUnits = allocation.QtyBaseUnits,
                UnitCost = allocation.UnitCost,
            });
        }
        line.CostOfGoodsSold = StockCost.Money(costConsumed);

        db.StockMovements.Add(MovementSnapshot.Apply(new StockMovement
        {
            Id = Guid.NewGuid(),
            ProductId = line.ProductId,
            StockLocationId = stockItem.StockLocationId,
            Type = StockMovementType.Sale,
            QuantityBaseUnits = -line.BaseQty,
            ReferenceType = "SalesInvoice",
            ReferenceId = line.SalesInvoiceId,
            ReferenceNo = invoiceNo,
            UserId = userId,
        }, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, line.Qty));
    }
}

using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

public class PurchaseService(SelloraDbContext db, IExchangeRateService exchangeRateService, IEffectivePermissionService? permissions = null, ITaxResolver? taxResolver = null,
    INotificationPublisher? notifications = null, IBusinessClock? businessClock = null) : IPurchaseService
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);
    private readonly ITaxResolver resolver = taxResolver ?? new TaxResolver(db);

    // Notifications (BR7, NT-D36, NT-D52): purchase items go to Purchase.View holders at the purchase's branch. Payloads carry document / payment amounts
    // and never unit or average cost; Pay / Refund / Return events are also visible to holders of that action's permission.
    private Task NotifyPurchaseAsync(string type, PurchaseOrder purchase, string[] permissions, object payload, bool warning, CancellationToken ct) =>
        notifications.PublishEventAsync(NotificationHooks.Fyi(type, NotificationCategories.Purchase, permissions, [purchase.BranchId], purchase.BranchId,
            new NotificationDocument(NotificationDocumentTypes.Purchase, purchase.Id, purchase.PurchaseNo), payload, warning: warning), ct);

    private static object PaymentInfo(PurchaseOrder purchase, string currencyCode, decimal amount, string? reason = null) => new
    {
        purchaseNo = purchase.PurchaseNo,
        currencyCode,
        amount,
        paidAmount = purchase.OriginalPaidAmount,
        dueAmount = purchase.OriginalDueAmount,
        paymentStatus = purchase.PaymentStatus.ToString(),
        reason,
    };

    public async Task<PurchaseOrder> CreatePurchaseAsync(CreatePurchaseInput input, Guid createdByUserId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        if (input.Lines.Count == 0)
        {
            throw new DomainValidationException("Lines", "Add at least one item.");
        }

        await using var transaction = await BeginAsync(ct);

        if (await Idempotency.FindAsync(db, createdByUserId, Idempotency.Purchase, input.IdempotencyKey, ct) is { } existingId)
        {
            return await db.PurchaseOrders.SingleOrDefaultAsync(p => p.Id == existingId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
        }

        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == input.SupplierId, ct)
            ?? throw new DomainValidationException("SupplierId", "Select a valid supplier.");
        if (!supplier.IsActive)
        {
            throw new DomainValidationException("SupplierId", "This supplier is inactive.");
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        await FinancialAccountRules.EnsureUsableAsync(db, input.PaidAmount > 0 ? input.AccountId : null, branch.Id, ct);

        var purchaseNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Purchase, branch, ct);

        // Product KEY SHARE first: a concurrent product-unit edit (FOR UPDATE) waits for this purchase to commit, so
        // the factor snapshotted below cannot change underneath it. Then the StockItems locks (fixed order, §5.4).
        // Phase 8b: received at the requested location, else the working branch's store (company-level locations need
        // Purchase.Create company-wide). Resolved before the locks, then re-read and re-checked under the location lock.
        var companyLevel = await StockLocationRules.HasCompanyLevelAsync(permissions, "Purchase.Create", ct);
        var locationId = await StockLocationRules.ResolveAsync(db, PostingKind.Purchase, input.StockLocationId, branch.Id, companyLevel, ct);
        await StockLocks.LockProductsKeyShareAsync(db, input.Lines.Select(l => l.ProductId), ct);

        // TP-3: place of supply (BR12) and the rate sets valid on the purchase date with the purchase profile (BR5, BR7). The profiles are then locked
        // FOR KEY SHARE (after the products, before the locations and StockItems: no new deadlock path) so a version cannot be superseded under this
        // purchase, and the versions are resolved again under the lock (TP3-Q6).
        var place = await resolver.ResolvePlaceOfSupplyAsync(TaxDirection.Purchase, branch.Id, supplier.Id, ct);
        var productIds = input.Lines.Select(l => l.ProductId).ToList();
        var rates = await resolver.ResolveRateSetsAsync(TaxDirection.Purchase, place.CountryId, input.PurchaseDate, productIds, "lines", ct);
        await StockLocks.LockTaxProfilesKeyShareAsync(db, rates.Values.Select(r => r.Rates.ProfileId), ct);
        if (db.Database.IsRelational())
        {
            var again = await resolver.ResolveRateSetsAsync(TaxDirection.Purchase, place.CountryId, input.PurchaseDate, productIds, "lines", ct);
            if (again.Any(kv => !rates.TryGetValue(kv.Key, out var first) || first.Rates.VersionId != kv.Value.Rates.VersionId || first.Rates.ProfileId != kv.Value.Rates.ProfileId))
            {
                throw new DomainValidationException("lines", "A tax rate changed while the purchase was being saved. Review the tax and save again.");
            }
        }

        await StockLocks.LockLocationsKeyShareAsync(db, [locationId], ct);
        await StockLocationRules.ResolveAsync(db, PostingKind.Purchase, locationId, branch.Id, companyLevel, ct);

        // Stock on hand and its average cost are read-modify-written below, so hold each (location, product) lock to commit.
        // The rows are created (QOH 0) first if this is a product's first stock-in, so the lock always has a row to hold.
        var stockItems = await StockLocks.EnsureAndLockStockItemsAsync(db, input.Lines.Select(l => (locationId, l.ProductId)), ct);

        // The supplier's *current* currency becomes this purchase's own snapshot; the rate is resolved for
        // the purchase date and stored on the purchase so later changes to the rate master never touch it.
        var transactionCurrency = await db.Currencies.SingleAsync(c => c.Id == supplier.CurrencyId, ct);
        if (!transactionCurrency.IsActive)
        {
            throw new DomainValidationException("SupplierId", $"This supplier's currency ({transactionCurrency.Code}) is inactive. Update the supplier's currency before purchasing from them.");
        }
        var rateToBase = await exchangeRateService.ResolveRateToBaseAsync(supplier.CurrencyId, input.PurchaseDate, ct);
        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;

        var purchase = new PurchaseOrder
        {
            Id = Guid.NewGuid(),
            PurchaseNo = purchaseNo,
            BranchId = branch.Id,
            StockLocationId = locationId,
            SupplierId = supplier.Id,
            SupplierName = supplier.Name, // PD-D27: frozen supplier display data (GSTIN as stored, PD-D40)
            SupplierGstin = supplier.Gstin,
            SupplierCity = supplier.City,
            SupplierStateName = supplier.StateId is not { } supplierStateId
                ? null
                : await db.States.AsNoTracking().Where(st => st.Id == supplierStateId).Select(st => st.Name).FirstOrDefaultAsync(ct),
            CurrencyId = supplier.CurrencyId,
            ExchangeRateToBase = rateToBase,
            PurchaseDate = input.PurchaseDate,
            SupplierInvoiceNumber = input.SupplierInvoiceNumber,
            Notes = input.Notes,
            PaymentMethod = input.PaymentMethod,
            Status = PurchaseStatus.Completed,
            CreatedByUserId = createdByUserId,
            RatesIncludeTax = input.RatesIncludeTax,
            BillDiscountPercent = input.BillDiscountPercent,
            PlaceOfSupply = place.Place,
            PlaceOfSupplyStateId = place.OwnStateId,
            SupplierStateId = place.PartyStateId,
            PartyTaxStatus = PartyTaxStatus.Unspecified,
        };

        // ---- 1. validate every line (units, quantities), collecting the errors of all lines
        var errors = new List<FieldError>();
        var prepared = new List<PreparedLine>(input.Lines.Count);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            try
            {
                prepared.Add(await PrepareLineAsync(i, input.Lines[i], ct));
            }
            catch (DomainValidationException ex)
            {
                errors.AddRange(ex.Errors);
            }
        }
        // TP-5a (T11): GST-taxable product without an HSN is an error once the company's HsnRequiredFrom date is reached.
        errors.AddRange(HsnRules.DocumentErrors(await db.BusinessSettings.AsNoTracking().Select(s => s.HsnRequiredFrom).FirstOrDefaultAsync(ct), input.PurchaseDate, productIds, rates));
        if (errors.Count > 0) throw new DomainValidationException(errors);

        // ---- 2. the calculator, in the document currency (BR22): its precision is the supplier currency's
        // UPI-D19: a payment amount is never silently rounded (to the purchase currency's decimals; 2 for rupees).
        PaymentReferences.EnsureAmountDecimals(input.PaidAmount, "PaidAmount", transactionCurrency.DecimalPrecision);
        var charges = await ResolveChargesAsync(input, ct);
        var calc = Calculate(input, place, rates, prepared, transactionCurrency.DecimalPrecision, charges);

        // ---- 3. convert each part and each row to base and build the lines
        var warnings = place.Warnings.Select(w => new PurchaseWarning("supplierId", w)).ToList();
        var warnedProducts = new HashSet<Guid>();
        decimal subtotal = 0, taxTotal = 0, taxableTotal = 0, otherChargesTotal = 0, discountTotal = 0, grandTotal = 0, originalGrandTotal = 0, billDiscount = 0, billCharges = 0;

        for (var i = 0; i < prepared.Count; i++)
        {
            var line = BuildLine(purchase, prepared[i], calc.Lines[i], rates[prepared[i].Product.Id], input, place.Place, rateToBase, basePrecision);
            purchase.Lines.Add(line);
            if (rates[line.ProductId] is { HsnWarning: true, HsnWarningMessage: { } hsnMessage } && warnedProducts.Add(line.ProductId))
            {
                warnings.Add(new PurchaseWarning($"lines[{i}].hsnCode", hsnMessage));
            }

            subtotal += ToBase(calc.Lines[i].Gross, rateToBase, basePrecision);
            taxTotal += line.TaxAmount;
            taxableTotal += line.TaxableValue;
            otherChargesTotal += line.OtherCharges + line.BillChargeShare;
            discountTotal += line.Discount + line.BillDiscountShare;
            grandTotal += line.LineTotal;
            originalGrandTotal += line.OriginalLineTotal!.Value;
            billDiscount += line.BillDiscountShare;
            billCharges += line.BillChargeShare;

            ApplyPurchaseLineToStock(line, stockItems[(locationId, line.ProductId)], purchaseNo, input.PurchaseDate, prepared[i].SupplierBatchNumber, createdByUserId);
        }

        if (charges.Count > 0) AddCharges(purchase, charges, calc, rateToBase, basePrecision);

        purchase.Subtotal = subtotal;
        purchase.TaxTotal = taxTotal;
        purchase.TaxableTotal = taxableTotal;
        purchase.OtherChargesTotal = otherChargesTotal;
        purchase.DiscountTotal = discountTotal;
        purchase.GrandTotal = grandTotal; // TP-3: Σ line totals (the old Subtotal + charges - discount + tax identity breaks for tax-inclusive lines)
        purchase.OriginalGrandTotal = originalGrandTotal;
        purchase.BillDiscountAmount = billDiscount;
        purchase.BillCharges = billCharges;
        purchase.OriginalBillDiscountAmount = calc.BillDiscountAmount;
        purchase.OriginalBillCharges = calc.Lines.Sum(l => l.BillChargeShare);
        purchase.Warnings = warnings;
        if (input.PaidAmount > 0)
        {
            RecordPayment(purchase, input.PaidAmount, input.PaymentMethod, input.PurchaseDate, createdByUserId, input.AccountId, transactionCurrency.DecimalPrecision, basePrecision,
                SupplierPaymentReference(input.PaymentMethod, input.Reference));
        }

        db.PurchaseOrders.Add(purchase);
        await NotifyPurchaseAsync(NotificationTypes.PurchaseCreated, purchase, ["Purchase.View"],
            new { purchaseNo = purchase.PurchaseNo, supplierName = supplier.Name, currencyCode = transactionCurrency.Code, grandTotal = purchase.OriginalGrandTotal, paidAmount = purchase.OriginalPaidAmount, lineCount = purchase.Lines.Count }, false, ct);
        AiAssistAudit.Append(db, createdByUserId, null, input.AiAssistedFields, AuditTargets.PurchaseOrder, purchase.Id, _ => purchase.Notes);
        Idempotency.Record(db, createdByUserId, Idempotency.Purchase, input.IdempotencyKey, purchase.Id);
        await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "AccountId", ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return purchase;
    }

    public async Task<PurchaseOrder?> UpdateHeaderAsync(Guid purchaseOrderId, UpdatePurchaseHeaderInput input, Guid userId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var purchase = await db.PurchaseOrders
            .SingleOrDefaultAsync(p => p.Id == purchaseOrderId, ct);
        if (purchase is null) return null;

        if (purchase.Status == PurchaseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This purchase is cancelled and cannot be edited.");
        }

        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);

        var changed = purchase.SupplierInvoiceNumber != input.SupplierInvoiceNumber || purchase.Notes != input.Notes;
        purchase.SupplierInvoiceNumber = input.SupplierInvoiceNumber;
        purchase.Notes = input.Notes;
        if (changed) await NotifyPurchaseAsync(NotificationTypes.PurchaseEdited, purchase, ["Purchase.View"], new { purchaseNo = purchase.PurchaseNo }, false, ct);

        AiAssistAudit.Append(db, userId, null, input.AiAssistedFields, AuditTargets.PurchaseOrder, purchase.Id, _ => purchase.Notes);
        await db.SaveChangesAsync(ct);
        return purchase;
    }

    public async Task<PurchaseOrder?> AddPaymentAsync(Guid purchaseOrderId, AddPurchasePaymentInput input, Guid paidByUserId, CancellationToken ct = default)
    {
        await using var transaction = await BeginAsync(ct);
        var purchase = await LockPurchaseAsync(purchaseOrderId, ct);
        if (purchase is null) return null;

        var currency = await db.Currencies.SingleAsync(c => c.Id == purchase.CurrencyId, ct);
        var precision = currency.DecimalPrecision;
        var foreign = purchase.ExchangeRateToBase != 1m;
        decimal InPurchaseCurrency(decimal amount) => foreign ? Math.Round(amount, precision, MidpointRounding.AwayFromZero) : amount;

        if (purchase.Status == PurchaseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This purchase is cancelled and cannot be paid.");
        }

        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);
        await FinancialAccountRules.EnsureUsableAsync(db, input.AccountId, purchase.BranchId, ct);

        var due = InPurchaseCurrency(purchase.OriginalDueAmount);
        if (due <= 0)
        {
            throw new DomainValidationException("Amount", "This purchase is already fully paid.");
        }

        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount", precision);
        var amount = InPurchaseCurrency(input.Amount);
        if (amount <= 0)
        {
            throw new DomainValidationException("Amount", "Payment amount must be greater than zero.");
        }
        if (InPurchaseCurrency(input.ExpectedDue) != due)
        {
            throw new DomainValidationException("ExpectedDue", $"The amount due has changed to {due.ToString($"F{precision}")}. Reload the purchase and try again.");
        }
        if (amount > due)
        {
            throw new DomainValidationException("Amount", $"Payment cannot exceed the outstanding due of {due.ToString($"F{precision}")} {currency.Code}.");
        }

        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;

        RecordPayment(purchase, amount, input.PaymentMethod, await clock.TodayAsync(purchase.BranchId, ct), paidByUserId, input.AccountId, precision, basePrecision,
            SupplierPaymentReference(input.PaymentMethod, input.Reference));
        await NotifyPurchaseAsync(purchase.PaymentStatus == PaymentStatus.Paid ? NotificationTypes.PurchasePaymentPaid : NotificationTypes.PurchasePaymentPartial,
            purchase, ["Purchase.View", "Purchase.Pay"], PaymentInfo(purchase, currency.Code, amount), false, ct);

        await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "AccountId", ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        purchase.Currency = currency;
        return purchase;
    }

    // FOR UPDATE serialises concurrent money operations on the same purchase, so the due or refundable amount they
    // are checked against cannot go stale between the read and the save. The in-memory test provider has neither
    // transactions nor row locks, hence the relational check.
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginAsync(CancellationToken ct) =>
        db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;

    private async Task<PurchaseOrder?> LockPurchaseAsync(Guid purchaseOrderId, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.PurchaseOrders
                .FromSqlInterpolated($"SELECT * FROM \"PurchaseOrders\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {purchaseOrderId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.PurchaseOrders.SingleOrDefaultAsync(p => p.Id == purchaseOrderId, ct);

    // A payment is recorded through here. See RecordEntry for the ledger mechanics.
    private void RecordPayment(PurchaseOrder purchase, decimal amount, PaymentMethod method, DateOnly paymentDate, Guid userId, Guid? accountId, int transactionPrecision, int basePrecision,
        string? reference = null) =>
        RecordEntry(purchase, PaymentEntryKind.Payment, amount, method, paymentDate, userId, accountId, null, null, null, transactionPrecision, basePrecision, reference: reference);

    // CB-D9: a supplier payment by card or bank transfer may carry a free-text reference (trimmed, up to 50, not unique); any other method ignores it.
    private static string? SupplierPaymentReference(PaymentMethod method, string? reference) =>
        method is PaymentMethod.Card or PaymentMethod.BankTransfer ? PaymentReferences.NormalizeRefundReference(reference) : null;

    // The one place money is recorded against a purchase. It appends a ledger row and moves the purchase's running
    // totals; an existing entry is never touched, and every entry writes its own financial transaction. The amount
    // is in the transaction currency and kept as entered; the base-currency figure uses the purchase's captured
    // rate. Each row's BaseAmount is the movement in the running base total (positive for a payment, and the size
    // of the drop for a refund), so the rows always net to PaidAmount. A reversal copies the original payment's
    // amount and base amount exactly instead of converting again.
    private void RecordEntry(
        PurchaseOrder purchase, PaymentEntryKind kind, decimal amount, PaymentMethod method, DateOnly date, Guid userId,
        Guid? accountId, string? reason, Guid? reversesPaymentId, Guid? purchaseReturnId, int transactionPrecision, int basePrecision,
        decimal? reversedBaseAmount = null, string? reference = null)
    {
        var basePaidBefore = purchase.PaidAmount;
        var rounded = purchase.ExchangeRateToBase == 1m ? amount : Math.Round(amount, transactionPrecision, MidpointRounding.AwayFromZero);

        decimal baseAmount;
        if (kind == PaymentEntryKind.Reversal)
        {
            purchase.OriginalPaidAmount -= rounded;
            purchase.PaidAmount -= reversedBaseAmount!.Value;
            baseAmount = reversedBaseAmount.Value;
        }
        else
        {
            var newOriginalPaid = kind == PaymentEntryKind.Payment ? purchase.OriginalPaidAmount + rounded : purchase.OriginalPaidAmount - rounded;
            ApplyPaidTotal(purchase, newOriginalPaid, transactionPrecision, basePrecision);
            baseAmount = Math.Abs(purchase.PaidAmount - basePaidBefore);
        }
        if (kind == PaymentEntryKind.Payment) purchase.PaymentMethod = method;

        var payment = new PurchasePayment
        {
            Id = Guid.NewGuid(),
            PurchaseOrderId = purchase.Id,
            Kind = kind,
            ReversesPaymentId = reversesPaymentId,
            PurchaseReturnId = purchaseReturnId,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            PaymentDate = date,
            Amount = rounded,
            ExchangeRateToBase = purchase.ExchangeRateToBase,
            BaseAmount = baseAmount,
            PaymentMethod = method,
            Reference = reference,
            CreatedByUserId = userId,
        };
        purchase.Payments.Add(payment);
        db.PurchasePayments.Add(payment);
        var money = FinancialTransaction.ForPurchasePayment(payment, purchase.CurrencyId, accountId);
        if (reference is not null) money.SourceReference = reference; // so the cash/bank statement shows it
        db.FinancialTransactions.Add(money);
    }

    // Converts the running paid total (transaction currency) to the base currency at the purchase's captured rate.
    // What is owed is the net total — the grand total less returned goods, or nothing once cancelled. Paying off
    // exactly the net total is booked as exactly the base net total, so rounding can never leave a stray paisa of
    // due on a settled foreign purchase; anything paid beyond it is converted on top.
    private static void ApplyPaidTotal(PurchaseOrder purchase, decimal amount, int transactionPrecision, int basePrecision)
    {
        if (purchase.ExchangeRateToBase == 1m)
        {
            purchase.OriginalPaidAmount = amount;
            purchase.PaidAmount = amount;
            return;
        }

        var cancelled = purchase.Status == PurchaseStatus.Cancelled;
        var netOriginal = cancelled ? 0 : purchase.OriginalNetTotal;
        var netBase = cancelled ? 0 : purchase.NetTotal;

        var original = Math.Round(amount, transactionPrecision, MidpointRounding.AwayFromZero);
        purchase.OriginalPaidAmount = original;
        if (original >= netOriginal)
        {
            purchase.PaidAmount = netBase + Math.Round((original - netOriginal) * purchase.ExchangeRateToBase, basePrecision, MidpointRounding.AwayFromZero);
            return;
        }

        // Rounding to the base precision must never make a part-payment look like a full one.
        var converted = Math.Round(original * purchase.ExchangeRateToBase, basePrecision, MidpointRounding.AwayFromZero);
        var oneBaseUnit = 1m / (decimal)Math.Pow(10, basePrecision);
        purchase.PaidAmount = converted >= netBase && netBase > 0 ? netBase - oneBaseUnit : converted;
    }

    public async Task<PurchaseOrder?> AddRefundAsync(Guid purchaseOrderId, AddPurchaseRefundInput input, Guid userId, CancellationToken ct = default)
    {
        await using var transaction = await BeginAsync(ct);
        var purchase = await LockPurchaseAsync(purchaseOrderId, ct);
        if (purchase is null) return null;

        var currency = await db.Currencies.SingleAsync(c => c.Id == purchase.CurrencyId, ct);
        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;

        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);
        await FinancialAccountRules.EnsureUsableAsync(db, input.AccountId, purchase.BranchId, ct);
        if (input.PurchaseReturnId is { } returnId
            && !await db.PurchaseReturns.AnyAsync(r => r.Id == returnId && r.PurchaseOrderId == purchase.Id, ct))
        {
            throw new DomainValidationException("PurchaseReturnId", "Select a return that belongs to this purchase.");
        }

        ValidateRefund(purchase, currency, input.Amount, input.ExpectedRefundable);
        RecordEntry(purchase, PaymentEntryKind.Refund, input.Amount, input.PaymentMethod, await clock.TodayAsync(purchase.BranchId, ct),
            userId, input.AccountId, input.Reason, null, input.PurchaseReturnId, currency.DecimalPrecision, basePrecision);
        await NotifyPurchaseAsync(NotificationTypes.PurchaseRefund, purchase, ["Purchase.View", "Purchase.Refund"], PaymentInfo(purchase, currency.Code, input.Amount, input.Reason), false, ct);

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        purchase.Currency = currency;
        return purchase;
    }

    private static void ValidateRefund(PurchaseOrder purchase, Currency currency, decimal amount, decimal? expectedRefundable)
    {
        var precision = currency.DecimalPrecision;
        PaymentReferences.EnsureAmountDecimals(amount, "Amount", precision);
        var refundable = Math.Round(purchase.OriginalRefundableAmount, precision, MidpointRounding.AwayFromZero);
        var rounded = Math.Round(amount, precision, MidpointRounding.AwayFromZero);
        if (refundable <= 0)
        {
            throw new DomainValidationException("Amount", "There is nothing to refund on this purchase.");
        }
        if (rounded <= 0)
        {
            throw new DomainValidationException("Amount", "Refund amount must be greater than zero.");
        }
        if (expectedRefundable is { } expected && Math.Round(expected, precision, MidpointRounding.AwayFromZero) != refundable)
        {
            throw new DomainValidationException("ExpectedRefundable", $"The refundable amount has changed to {refundable.ToString($"F{precision}")}. Reload the purchase and try again.");
        }
        if (rounded > refundable)
        {
            throw new DomainValidationException("Amount", $"Refund cannot exceed the refundable amount of {refundable.ToString($"F{precision}")} {currency.Code}.");
        }
    }

    public async Task<PurchaseOrder?> ReversePaymentAsync(Guid purchaseOrderId, Guid paymentId, ReversePaymentInput input, Guid userId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        await using var transaction = await BeginAsync(ct);
        var purchase = await LockPurchaseAsync(purchaseOrderId, ct);
        if (purchase is null) return null;
        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);

        var payment = await db.PurchasePayments.SingleOrDefaultAsync(p => p.Id == paymentId && p.PurchaseOrderId == purchase.Id, ct)
            ?? throw new DomainValidationException("PaymentId", "Payment not found on this purchase.");
        if (payment.Kind != PaymentEntryKind.Payment)
        {
            throw new DomainValidationException("PaymentId", "Only a payment can be reversed.");
        }
        if (await db.PurchasePayments.AnyAsync(p => p.ReversesPaymentId == payment.Id, ct))
        {
            throw new DomainValidationException("PaymentId", "This payment has already been reversed.");
        }
        if (purchase.OriginalPaidAmount < payment.Amount || purchase.PaidAmount < payment.BaseAmount)
        {
            throw new DomainValidationException("PaymentId", "This payment can't be reversed because part of it has since been refunded.");
        }

        var currency = await db.Currencies.SingleAsync(c => c.Id == purchase.CurrencyId, ct);
        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;

        // The reversal goes back through the same account the payment came out of.
        var accountId = await db.FinancialTransactions.Where(t => t.PurchasePaymentId == payment.Id).Select(t => t.AccountId).SingleOrDefaultAsync(ct);
        RecordEntry(purchase, PaymentEntryKind.Reversal, payment.Amount, payment.PaymentMethod, await clock.TodayAsync(purchase.BranchId, ct),
            userId, accountId, input.Reason, payment.Id, null, currency.DecimalPrecision, basePrecision, reversedBaseAmount: payment.BaseAmount);
        await NotifyPurchaseAsync(NotificationTypes.PurchasePaymentReversed, purchase, ["Purchase.View", "Purchase.Pay"], PaymentInfo(purchase, currency.Code, payment.Amount, input.Reason), true, ct);

        // The marker is best effort (D6): only looked up when AI fields were sent, and a missing entry skips it instead of failing the save.
        if (input.AiAssistedFields is { Count: > 0 })
        {
            var reversalEntry = db.PurchasePayments.Local.FirstOrDefault(p => p.ReversesPaymentId == payment.Id);
            if (reversalEntry is not null)
                AiAssistAudit.Append(db, userId, null, input.AiAssistedFields, AuditTargets.PurchasePayment, reversalEntry.Id, _ => reversalEntry.Reason);
        }
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        purchase.Currency = currency;
        return purchase;
    }

    public async Task<PurchaseReturn> CreateReturnAsync(CreatePurchaseReturnInput input, Guid userId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        if (input.Lines.Count == 0)
        {
            throw new DomainValidationException("Lines", "Choose at least one item to return.");
        }
        if (input.Lines.Select(l => l.PurchaseOrderLineId).Distinct().Count() != input.Lines.Count)
        {
            throw new DomainValidationException("Lines", "Each item can only be listed once.");
        }
        if (input.ReturnDate > (await clock.TodayAsync(null, ct)).AddDays(1)) // one day of grace, as before; based on the business date (#80)
        {
            throw new DomainValidationException("ReturnDate", "Return date cannot be in the future.");
        }

        await using var transaction = await BeginAsync(ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.PurchaseReturn, input.IdempotencyKey, ct) is { } existingReturnId)
        {
            var replayed = await db.PurchaseReturns.Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == existingReturnId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
            // A key reused for another purchase must not answer with an unrelated return.
            if (replayed.PurchaseOrderId != input.PurchaseOrderId)
            {
                throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for a return against a different purchase. Use a new key.");
            }
            return replayed;
        }

        var purchase = await LockPurchaseAsync(input.PurchaseOrderId, ct)
            ?? throw new DomainValidationException("PurchaseOrderId", "Select a valid purchase.");
        if (purchase.Status == PurchaseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This purchase is cancelled, so nothing can be returned against it.");
        }
        if (input.ReturnDate < purchase.PurchaseDate)
        {
            throw new DomainValidationException("ReturnDate", "Return date cannot be before the purchase date.");
        }

        var returnBranch = await BranchRules.ResolveReturnBranchAsync(db, purchase.BranchId, ct);

        var currency = await db.Currencies.SingleAsync(c => c.Id == purchase.CurrencyId, ct);
        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;
        var purchaseLineProductIds = await db.PurchaseOrderLines.Where(l => l.PurchaseOrderId == purchase.Id).Select(l => l.ProductId).ToListAsync(ct);
        // Lock order: PurchaseOrders (above) -> Products KEY SHARE -> StockItems. The return reads the factor of a unit
        // that history may not yet reference, so a concurrent product-unit edit must wait until this commits.
        await StockLocks.LockProductsKeyShareAsync(db, purchaseLineProductIds, ct);
        // Phase 10 D2: goods go out of the requested location (default: where the purchase was received), which must be
        // usable by the purchase's branch. Resolved before the lock, locked, then re-checked under the lock.
        var companyLevel = await StockLocationRules.HasCompanyLevelAsync(permissions, "Purchase.Return", ct);
        var locationId = await StockLocationRules.ResolveReturnSourceAsync(db, input.StockLocationId, purchase.StockLocationId, purchase.BranchId, companyLevel, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [locationId], ct);
        await StockLocationRules.ResolveReturnSourceAsync(db, locationId, purchase.StockLocationId, purchase.BranchId, companyLevel, ct);
        // Lock the stock rows before reading the batches, so the remaining quantities checked below are current.
        var stockItems = await StockLocks.EnsureAndLockStockItemsAsync(db, purchaseLineProductIds.Select(id => (locationId, id)), ct);
        var lines = await db.PurchaseOrderLines.Include(l => l.Product).ThenInclude(p => p.BaseUnit).Include(l => l.Batch).Include(l => l.Tax).Include(l => l.Taxes)
            .Where(l => l.PurchaseOrderId == purchase.Id).ToListAsync(ct);
        var priorReturns = await db.PurchaseReturnLines.Include(r => r.Taxes)
            .Where(r => r.PurchaseOrderLine.PurchaseOrderId == purchase.Id).ToListAsync(ct);
        var productUnits = await db.ProductUnits.Include(u => u.Unit)
            .Where(u => purchaseLineProductIds.Contains(u.ProductId)).ToListAsync(ct);

        var purchaseReturn = new PurchaseReturn
        {
            Id = Guid.NewGuid(),
            ReturnNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.PurchaseReturn, returnBranch, ct),
            BranchId = returnBranch.Id,
            StockLocationId = locationId,
            PurchaseOrderId = purchase.Id,
            ReturnDate = input.ReturnDate,
            Reason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim(),
            CreatedByUserId = userId,
        };

        foreach (var requested in input.Lines)
        {
            var line = lines.SingleOrDefault(l => l.Id == requested.PurchaseOrderLineId)
                ?? throw new DomainValidationException("Lines", "One of the items does not belong to this purchase.");
            var batch = line.Batch ?? throw new InvalidOperationException($"Purchase line {line.Id} has no batch.");
            var baseUnit = line.Product.BaseUnit;

            // The return unit: the line's own unit (even if deactivated since) or any active unit of the product.
            // Purchasable/sellable flags do not apply - a return reverses goods that were physically received.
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

            var prior = priorReturns.Where(r => r.PurchaseOrderLineId == line.Id).ToList();
            var returnableBase = line.BaseQty - prior.Sum(r => r.BaseQty);
            if (baseQty > returnableBase)
            {
                throw new DomainValidationException("Lines", $"Only {StockQuantity.Format(returnableBase)} {baseUnit.ShortCode} of {line.Product.Name} can still be returned.");
            }
            await StockAvailability.EnsureInBatchAsync(db, batch.Id, locationId, line.ProductId, baseQty,
                inStock => new DomainValidationException("Lines", $"Only {StockQuantity.Format(inStock)} {baseUnit.ShortCode} of {line.Product.Name} from this purchase is still in stock to return."), ct);

            // Returning whatever is left takes the exact remainder, so per-line rounding can never leave a stray
            // paisa of credit unissued (or issue one too many) once an item is fully returned. Credit is prorated
            // by base quantity, so returns in different units of the same line add up. Every tax row of the original is
            // reversed on its own (BR25, TaxReversal) and the return line's tax is the sum of the returned rows (DQ-TP2-4);
            // the document-currency values of a TP-3 purchase are reversed at that currency's precision.
            var taxable = TaxReversal.Share(line.TaxableValue, prior.Sum(r => r.TaxableValue), baseQty, returnableBase, line.BaseQty, basePrecision);
            var rows = TaxReversal.ReverseRows(
                OriginalRows(line), prior.SelectMany(r => r.Taxes).Select(t => ToRow(t, original: false)).ToList(), baseQty, returnableBase, line.BaseQty, basePrecision);
            var tax = rows.Sum(r => r.TaxAmount);

            var returnLine = new PurchaseReturnLine
            {
                Id = Guid.NewGuid(),
                PurchaseReturnId = purchaseReturn.Id,
                PurchaseOrderLineId = line.Id,
                ProductId = line.ProductId,
                ProductUnitId = productUnit.Id,
                UnitId = productUnit.UnitId,
                UnitCode = productUnit.Unit.ShortCode,
                ConversionFactorToBase = productUnit.ConversionFactorToBase,
                Qty = qty,
                BaseQty = baseQty,
                TaxableValue = taxable,
                TaxAmount = tax,
                LineTotal = taxable + tax,
                CostRemoved = StockCost.Money(baseQty * batch.UnitCost),
                TaxProfileId = line.TaxProfileId,
                TaxProfileVersionId = line.TaxProfileVersionId,
                PlaceOfSupply = line.PlaceOfSupply,
            };

            // Document-currency twins: only for a TP-3 original (NULL on history, which keeps the old proportional rule below).
            IReadOnlyList<TaxRowResult>? originalRows = null;
            if (line.OriginalTaxableValue is { } originalTaxable)
            {
                returnLine.OriginalTaxableValue = TaxReversal.Share(
                    originalTaxable, prior.Sum(r => r.OriginalTaxableValue ?? 0m), baseQty, returnableBase, line.BaseQty, currency.DecimalPrecision);
                originalRows = TaxReversal.ReverseRows(
                    OriginalRows(line, original: true), prior.SelectMany(r => r.Taxes).Select(t => ToRow(t, original: true)).ToList(),
                    baseQty, returnableBase, line.BaseQty, currency.DecimalPrecision);
                returnLine.OriginalTaxAmount = originalRows.Sum(r => r.TaxAmount);
            }

            foreach (var row in rows)
            {
                var originalRow = originalRows?.SingleOrDefault(o => TaxReversal.RowKey(o.ComponentId, o.Code) == TaxReversal.RowKey(row.ComponentId, row.Code));
                var source = line.Taxes.FirstOrDefault(t => TaxReversal.RowKey(t.TaxComponentId, t.ComponentCode) == TaxReversal.RowKey(row.ComponentId, row.Code));
                var legacy = row.ComponentId is null && source?.Treatment is null && rows.Count == 1; // the one legacy row keeps the id the SQL catch-up gives it
                returnLine.Taxes.Add(new PurchaseReturnLineTax
                {
                    Id = legacy ? TaxSeedData.LegacyLineTaxId(returnLine.Id) : Guid.NewGuid(),
                    PurchaseReturnLineId = returnLine.Id,
                    TaxComponentId = row.ComponentId,
                    ComponentCode = row.Code,
                    Kind = row.Kind,
                    Method = row.Method,
                    RatePercent = row.RatePercent,
                    AmountPerBaseUnit = row.AmountPerBaseUnit,
                    BaseAmount = row.BaseAmount,
                    TaxAmount = row.TaxAmount,
                    Treatment = source?.Treatment,
                    OriginalBaseAmount = originalRow?.BaseAmount,
                    OriginalTaxAmount = originalRow?.TaxAmount,
                });
            }
            purchaseReturn.Lines.Add(returnLine);
            priorReturns.Add(returnLine);
            purchaseReturn.TaxableTotal += taxable;
            purchaseReturn.TaxTotal += tax;

            // R3c (Q12): the credit is the original line value; what a landed-cost adjustment added to the batch cost of the returned stock is written off as a cost variance.
            var costGap = returnLine.CostRemoved - StockCost.Money(baseQty * line.UnitCost);
            if (costGap != 0m)
            {
                db.CostVariances.Add(new CostVariance
                {
                    Id = Guid.NewGuid(),
                    BranchId = returnBranch.Id,
                    ProductId = line.ProductId,
                    PurchaseBatchId = batch.Id,
                    SourceType = CostVarianceSourceType.PurchaseReturn,
                    SourceId = purchaseReturn.Id,
                    SourceNo = purchaseReturn.ReturnNo,
                    BaseQty = baseQty,
                    Amount = costGap,
                    UserId = userId,
                });
            }

            // Take the stock out of the batch and off the product's on-hand figures, valuing it at the batch cost.
            await StockPosting.IssueFromBatchAsync(db, stockItems[(locationId, line.ProductId)], batch, baseQty, ct);

            db.StockMovements.Add(MovementSnapshot.Apply(new StockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = line.ProductId,
                StockLocationId = locationId,
                Type = StockMovementType.PurchaseReturn,
                PurchaseBatchId = batch.Id,
                QuantityBaseUnits = -baseQty,
                ReferenceType = "PurchaseReturn",
                ReferenceId = purchaseReturn.Id,
                ReferenceNo = purchaseReturn.ReturnNo,
                UserId = userId,
                Notes = $"Returned to supplier from {purchase.PurchaseNo}",
            }, returnLine.ProductUnitId, returnLine.UnitCode, returnLine.ConversionFactorToBase, returnLine.Qty));
        }

        purchaseReturn.Total = purchaseReturn.TaxableTotal + purchaseReturn.TaxTotal;

        // The same credit in the purchase's own currency. A TP-3 purchase reversed its document-currency values line by line, so the credit
        // is their sum. A legacy purchase keeps the old rule: returning the last of the goods credits exactly what is left of the original
        // total; otherwise the base credit's share of the purchase is applied to it.
        decimal originalCredit;
        var originalLeft = purchase.OriginalGrandTotal - purchase.OriginalReturnedAmount;
        if (purchaseReturn.Lines.All(l => l.OriginalTaxableValue is not null))
        {
            originalCredit = purchaseReturn.Lines.Sum(l => l.OriginalTaxableValue!.Value + l.OriginalTaxAmount!.Value);
        }
        else if (purchase.ExchangeRateToBase == 1m)
        {
            originalCredit = purchaseReturn.Total;
        }
        else if (purchase.ReturnedAmount + purchaseReturn.Total >= purchase.GrandTotal)
        {
            originalCredit = originalLeft;
        }
        else
        {
            originalCredit = Math.Min(originalLeft,
                Math.Round(purchaseReturn.Total / purchase.GrandTotal * purchase.OriginalGrandTotal, currency.DecimalPrecision, MidpointRounding.AwayFromZero));
        }
        purchaseReturn.OriginalTotal = originalCredit;
        purchase.ReturnedAmount += purchaseReturn.Total;
        purchase.OriginalReturnedAmount += originalCredit;
        db.PurchaseReturns.Add(purchaseReturn);
        Idempotency.Record(db, userId, Idempotency.PurchaseReturn, input.IdempotencyKey, purchaseReturn.Id);

        if (input.Refund is { } refund)
        {
            await FinancialAccountRules.EnsureUsableAsync(db, refund.AccountId, purchase.BranchId, ct);
            ValidateRefund(purchase, currency, refund.Amount, null);
            RecordEntry(purchase, PaymentEntryKind.Refund, refund.Amount, refund.PaymentMethod, input.ReturnDate,
                userId, refund.AccountId, refund.Reason, null, purchaseReturn.Id, currency.DecimalPrecision, basePrecision);
            await NotifyPurchaseAsync(NotificationTypes.PurchaseRefund, purchase, ["Purchase.View", "Purchase.Refund"], PaymentInfo(purchase, currency.Code, refund.Amount, refund.Reason), false, ct);
        }
        await NotifyPurchaseAsync(NotificationTypes.PurchaseReturn, purchase, ["Purchase.View", "Purchase.Return"],
            new { purchaseNo = purchase.PurchaseNo, returnNo = purchaseReturn.ReturnNo, returnId = purchaseReturn.Id, currencyCode = currency.Code, total = purchaseReturn.OriginalTotal }, false, ct);

        AiAssistAudit.Append(db, userId, null, input.AiAssistedFields, AuditTargets.PurchaseReturn, purchaseReturn.Id, _ => purchaseReturn.Reason);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return purchaseReturn;
    }

    public async Task CancelPurchaseAsync(Guid purchaseOrderId, Guid cancelledByUserId, CancellationToken ct = default)
    {
        await using var transaction = await BeginAsync(ct);
        var locked = await LockPurchaseAsync(purchaseOrderId, ct) ?? throw new DomainValidationException("Id", "Purchase not found.");
        BranchRules.EnsureCanAccessDocument(db, locked.BranchId);
        var locationId = locked.StockLocationId;
        await StockLocks.LockLocationsKeyShareAsync(db, [locationId], ct);
        var stockItems = await StockLocks.EnsureAndLockStockItemsAsync(db,
            (await db.PurchaseOrderLines.Where(l => l.PurchaseOrderId == purchaseOrderId).Select(l => l.ProductId).ToListAsync(ct)).Select(id => (locationId, id)), ct);

        var purchase = await db.PurchaseOrders
            .Include(p => p.Lines).ThenInclude(l => l.Batch)
            .SingleAsync(p => p.Id == purchaseOrderId, ct);

        if (purchase.Status == PurchaseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This purchase has already been cancelled.");
        }
        if (await db.PurchaseReturns.AnyAsync(r => r.PurchaseOrderId == purchase.Id, ct))
        {
            throw new DomainValidationException("Status", "Cannot cancel — items from this purchase have been returned.");
        }
        // R3c (BR30): a late landed-cost document must be reversed first, so the batch costs are back to the receipt's before the receipt is taken out.
        if (await db.PurchaseCostAdjustments.Where(a => a.PurchaseOrderId == purchase.Id && a.Kind == PurchaseCostAdjustmentKind.Charge && a.ReversedAt == null)
                .OrderBy(a => a.AdjustmentNo).Select(a => a.AdjustmentNo).FirstOrDefaultAsync(ct) is { } openAdjustment)
        {
            throw new DomainValidationException("Status", $"Cannot cancel — reverse landed-cost adjustment {openAdjustment} first.");
        }

        foreach (var line in purchase.Lines)
        {
            var batch = line.Batch ?? throw new InvalidOperationException($"Purchase line {line.Id} has no batch.");
            if (batch.RemainingBaseQty != batch.PurchasedBaseQty
                || await StockPosting.BalanceAsync(db, batch.Id, locationId, ct) != batch.PurchasedBaseQty)
            {
                throw new DomainValidationException("Status", "Cannot cancel — stock from this purchase has already been sold.");
            }
            if (batch.PurchasedBaseQty != line.BaseQty)
            {
                throw new DomainValidationException("Lines", $"Cannot cancel — the stock batch of a line on {purchase.PurchaseNo} does not match the line quantity.");
            }
        }

        // FI-D32: removing the receipt must not take on-hand below what shipments have reserved (checked per product, summed over lines).
        await StockAvailability.EnsureAsync(db, stockItems,
            purchase.Lines.Select(l => new StockAvailability.Requirement(locationId, l.ProductId, l.BaseQty)),
            s => new DomainValidationException("Status",
                $"Cannot cancel — {Math.Max(0m, s.Requested - s.Available):0.###} of the {s.Requested:0.###} to remove is reserved for shipments; only {Math.Max(0m, s.Available):0.###} is unreserved. Release the reservations first."),
            ct);

        foreach (var line in purchase.Lines)
        {
            var batch = line.Batch!;
            await StockPosting.ReverseReceiptAsync(db, stockItems[(locationId, line.ProductId)], batch, ct);

            db.StockMovements.Add(MovementSnapshot.Apply(new StockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = line.ProductId,
                StockLocationId = locationId,
                Type = StockMovementType.PurchaseCancellation,
                PurchaseBatchId = batch.Id,
                QuantityBaseUnits = -line.BaseQty,
                ReferenceType = "PurchaseOrder",
                ReferenceId = purchase.Id,
                ReferenceNo = purchase.PurchaseNo,
                UserId = cancelledByUserId,
                Notes = "Purchase cancelled",
            }, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, line.Qty));
        }

        purchase.Status = PurchaseStatus.Cancelled;
        purchase.CancelledAt = DateTimeOffset.UtcNow;
        purchase.CancelledByUserId = cancelledByUserId;
        await NotifyPurchaseAsync(NotificationTypes.PurchaseCancelled, purchase, ["Purchase.View"], new { purchaseNo = purchase.PurchaseNo }, true, ct);

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    // A tax row as the reversal helper reads it: the base-currency amounts, or (original) the document-currency ones.
    private static TaxRowResult ToRow(PurchaseLineTaxBase t, bool original) => new(
        t.TaxComponentId, t.ComponentCode, t.Kind, t.Method, t.RatePercent, t.AmountPerBaseUnit,
        original ? t.OriginalBaseAmount ?? t.BaseAmount : t.BaseAmount, original ? t.OriginalTaxAmount ?? t.TaxAmount : t.TaxAmount);

    // The rows of a purchase line to reverse. A line without rows (history that missed the catch-up) reverses as the one legacy row it would have had.
    private static IReadOnlyList<TaxRowResult> OriginalRows(PurchaseOrderLine line, bool original = false) =>
        line.Taxes.Count > 0
            ? line.Taxes.Select(t => ToRow(t, original)).ToList()
            : [new TaxRowResult(null, line.Tax.Name, TaxComponentKind.Other, TaxCalculationMethod.Percent, line.TaxRatePercent, null,
                original ? line.OriginalTaxableValue ?? line.TaxableValue : line.TaxableValue, original ? line.OriginalTaxAmount ?? line.TaxAmount : line.TaxAmount)];

    // The supplier's lot number is kept exactly as entered; a blank entry just means "none given".
    private static string? NormalizeSupplierBatchNumber(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > 60)
        {
            throw new DomainValidationException(field, "Supplier batch number can be at most 60 characters.");
        }
        return value;
    }

    /// <summary>A line whose product, unit and quantities were checked (all in the entered document currency; nothing converted yet).</summary>
    private sealed record PreparedLine(PurchaseLineInput Input, Product Product, ProductUnit Unit, decimal BaseQty, string? SupplierBatchNumber);

    // The product, unit and quantity rules of a purchase line. Errors are keyed lines[i].field so the form can map them to the row.
    private async Task<PreparedLine> PrepareLineAsync(int index, PurchaseLineInput input, CancellationToken ct)
    {
        string Key(string field) => $"lines[{index}].{field}";
        var errors = new List<FieldError>();
        void Fail(string field, string message) => errors.Add(new FieldError(Key(field), message));

        if (input.Qty <= 0) Fail("qty", "Quantity must be greater than zero.");
        if (input.Rate < 0) Fail("rate", "Rate cannot be negative.");
        string? supplierBatchNumber = null;
        try
        {
            supplierBatchNumber = NormalizeSupplierBatchNumber(input.SupplierBatchNumber, Key("supplierBatchNumber"));
        }
        catch (DomainValidationException ex)
        {
            errors.AddRange(ex.Errors);
        }

        // R3a: the MRP is stored as entered, with this unit's factor (DQ1).
        try
        {
            MrpRules.Validate(input.Mrp, Key("mrp"));
        }
        catch (DomainValidationException ex)
        {
            errors.AddRange(ex.Errors);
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
        else if (!productUnit.IsPurchasable) Fail("productUnitId", $"{unitDisplay} cannot be purchased for {product.Name}.");
        if (errors.Count > 0) throw new DomainValidationException(errors);
        if (input.Mrp is not null) MrpRules.EnsureFactorStorable(productUnit.ConversionFactorToBase, Key("mrp"));

        // The stored factor is snapshotted onto the line; history is never recomputed from configuration.
        StockQuantity.EnsureEnteredDecimals(input.Qty, productUnit.Unit.DecimalPlaces, unitDisplay, Key("qty"));
        var baseQty = input.Qty * productUnit.ConversionFactorToBase;
        StockQuantity.EnsureStorable(baseQty, Key("qty"));
        StockQuantity.EnsureWithinBaseDecimals(input.Qty, productUnit.Unit.ShortCode, baseQty, product.BaseUnit, Key("qty"));
        return new PreparedLine(input, product, productUnit, baseQty, supplierBatchNumber);
    }

    // The tax calculator on the document as entered (document currency, precision of the supplier's currency; BR22). Its field names
    // (lines[i].unitPrice) are mapped to the request's (lines[i].rate).
    private static TaxDocumentResult Calculate(
        CreatePurchaseInput input, PlaceOfSupplyResolution place, IReadOnlyDictionary<Guid, ResolvedLineRates> rates, IReadOnlyList<PreparedLine> lines, int precision,
        IReadOnlyList<ResolvedCharge> charges)
    {
        var calcLines = lines.Select(l => new TaxCalcLine(
            l.Input.Qty, l.BaseQty, l.Input.Rate, l.Input.Discount, l.Input.OtherCharges, input.RatesIncludeTax, rates[l.Product.Id].Rates)).ToList();
        try
        {
            // R3c: no typed charges (and no billCharges) keeps the single by-value spread of today (Charges null).
            var typed = charges.Count == 0 ? null : charges.Select(c => new TaxCalcCharge(c.Amount, c.Basis)).ToList();
            return TaxCalculator.Calculate(new TaxCalcDocument(
                precision, place.Place, PartyTaxStatus.Unspecified, input.BillDiscountPercent, input.BillDiscountAmount, input.BillCharges, calcLines, typed));
        }
        catch (DomainValidationException ex)
        {
            // Request names: the calculator's unitPrice is the line's rate, and its single billDiscount is whichever of percent/amount the caller sent.
            // A bill-charges-only request became one Other charge: its errors are the billCharges field's.
            var discountField = input.BillDiscountPercent is not null ? "billDiscountPercent" : "billDiscountAmount";
            var fromBillCharges = input.Charges is not { Count: > 0 };
            throw new DomainValidationException(ex.Errors.Select(e => e with
            {
                Field = e.Field == "billDiscount" ? discountField
                    : fromBillCharges && e.Field.StartsWith("charges[", StringComparison.Ordinal) ? "billCharges"
                    : e.Field.Replace(".unitPrice", ".rate", StringComparison.Ordinal),
            }).ToList());
        }
    }

    /// <summary>R3c: a charge with its type resolved (name snapshot) and its position.</summary>
    private sealed record ResolvedCharge(Guid TypeId, string TypeName, decimal Amount, AllocationBasis Basis, string? SupplierBillRef, short SortOrder);

    // R3c (Q16): typed charges are checked against the company's active types (errors charges[i].chargeTypeId / allocationBasis); a request with only billCharges (> 0) becomes one
    // "Other" charge allocated by value, so its totals equal the old single spread. Amount rules (negative, decimals, sum) are the calculator's.
    private async Task<IReadOnlyList<ResolvedCharge>> ResolveChargesAsync(CreatePurchaseInput input, CancellationToken ct)
    {
        if (input.Charges is { Count: > 0 } requested)
        {
            var ids = requested.Select(c => c.ChargeTypeId).Distinct().ToList();
            var types = await db.PurchaseChargeTypes.AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            var errors = new List<FieldError>();
            var resolved = new List<ResolvedCharge>(requested.Count);
            for (var i = 0; i < requested.Count; i++)
            {
                if (!types.TryGetValue(requested[i].ChargeTypeId, out var type) || !type.IsActive)
                {
                    errors.Add(new FieldError($"charges[{i}].chargeTypeId", "Select a valid, active charge type."));
                    continue;
                }
                var reference = string.IsNullOrWhiteSpace(requested[i].SupplierBillRef) ? null : requested[i].SupplierBillRef!.Trim();
                if (reference is { Length: > 60 }) errors.Add(new FieldError($"charges[{i}].supplierBillRef", "The supplier bill reference can be at most 60 characters."));
                resolved.Add(new ResolvedCharge(type.Id, type.Name, requested[i].Amount, requested[i].AllocationBasis, reference, (short)i));
            }
            if (errors.Count > 0) throw new DomainValidationException(errors);
            return resolved;
        }

        if (input.BillCharges > 0)
        {
            // Every company has it (migration, PlatformService, DbSeeder); a company set up outside those paths gets the system type with this purchase.
            var other = await db.PurchaseChargeTypes.SingleOrDefaultAsync(t => t.Code == "Other", ct);
            if (other is null)
            {
                other = new PurchaseChargeType { Id = Guid.NewGuid(), Code = "Other", Name = "Other", IsSystem = true, SortOrder = 4 };
                db.PurchaseChargeTypes.Add(other);
            }
            return [new ResolvedCharge(other.Id, other.Name, input.BillCharges, AllocationBasis.Value, null, 0)];
        }
        return [];
    }

    // R3c: persists the typed charges and their per-line allocations in the base currency. Each line's allocations add up exactly to its base BillChargeShare (the rounding
    // difference of converting shares one by one goes to the line's largest share), and a charge's base amount is the sum of its allocations, so the charges sum to the bill charges.
    private void AddCharges(PurchaseOrder purchase, IReadOnlyList<ResolvedCharge> charges, TaxDocumentResult calc, decimal rateToBase, int basePrecision)
    {
        var shares = calc.ChargeShares ?? throw new InvalidOperationException("Typed charges were not allocated by the calculator.");
        var lines = purchase.Lines.ToList();
        var allocated = new decimal[charges.Count, lines.Count];
        for (var l = 0; l < lines.Count; l++)
        {
            var sum = 0m;
            var largest = 0;
            for (var c = 0; c < charges.Count; c++)
            {
                allocated[c, l] = ToBase(shares[c][l], rateToBase, basePrecision);
                sum += allocated[c, l];
                if (shares[c][l] >= shares[largest][l]) largest = c;
            }
            allocated[largest, l] += lines[l].BillChargeShare - sum;
        }

        for (var c = 0; c < charges.Count; c++)
        {
            var charge = new PurchaseCharge
            {
                Id = Guid.NewGuid(),
                PurchaseOrderId = purchase.Id,
                ChargeTypeId = charges[c].TypeId,
                ChargeTypeName = charges[c].TypeName,
                OriginalAmount = charges[c].Amount,
                AllocationBasis = charges[c].Basis,
                SupplierBillRef = charges[c].SupplierBillRef,
                SortOrder = charges[c].SortOrder,
            };
            var total = 0m;
            for (var l = 0; l < lines.Count; l++)
            {
                charge.Allocations.Add(new PurchaseChargeAllocation
                {
                    Id = Guid.NewGuid(),
                    PurchaseChargeId = charge.Id,
                    PurchaseOrderLineId = lines[l].Id,
                    Amount = allocated[c, l],
                    OriginalAmount = shares[c][l],
                });
                total += allocated[c, l];
            }
            charge.Amount = total;
            db.PurchaseCharges.Add(charge);
        }
    }

    // A foreign invoice's figures exist in whole units of its own currency (the calculator rounded each to that precision), and only
    // those rounded figures are converted, so original x rate stays consistent with the base value (the rule of the old BuildLineAsync).
    private static decimal ToBase(decimal amount, decimal rateToBase, int basePrecision) =>
        rateToBase != 1m ? Math.Round(amount * rateToBase, basePrecision, MidpointRounding.AwayFromZero) : amount;

    // The line with every monetary field in the business base currency; the document-currency values of the calculator are kept in the
    // Original* columns (always set for a TP-3 purchase, so NULL means history). The taxable value includes the bill charge share and the
    // line's other charges and is net of line and bill discount, and the landed cost per base unit is derived from it (AC9). Cost excludes tax (TP3-Q3).
    private static PurchaseOrderLine BuildLine(
        PurchaseOrder purchase, PreparedLine prepared, TaxLineResult calc, ResolvedLineRates rates, CreatePurchaseInput input,
        PlaceOfSupply place, decimal rateToBase, int basePrecision)
    {
        decimal Base(decimal amount) => ToBase(amount, rateToBase, basePrecision);
        var gross = Base(calc.Gross);
        var lineDiscount = Base(calc.LineDiscount);
        var billDiscountShare = Base(calc.BillDiscountShare);
        var billChargeShare = Base(calc.BillChargeShare);
        var otherCharges = Base(calc.OtherCharges);
        // Exclusive: the base taxable value is the sum of the separately converted parts (so the header and lines add up), hence for a foreign supplier
        // OriginalTaxableValue x rate can differ from it by up to one base unit per line (accepted, TP3-Q5). Inclusive lines convert the taxable value itself.
        var taxableValue = input.RatesIncludeTax ? Base(calc.Taxable) : gross - lineDiscount - billDiscountShare + billChargeShare + otherCharges;

        var lineId = Guid.NewGuid();
        var rows = calc.Rows.Select(r => new PurchaseOrderLineTax
        {
            Id = Guid.NewGuid(),
            PurchaseOrderLineId = lineId,
            TaxComponentId = r.ComponentId,
            ComponentCode = r.Code,
            Kind = r.Kind,
            Method = r.Method,
            RatePercent = r.RatePercent,
            AmountPerBaseUnit = r.AmountPerBaseUnit,
            // A per-unit row's base amount is the base quantity, not money (DQ-TP2-6): copied, not converted.
            BaseAmount = r.Method == TaxCalculationMethod.AmountPerBaseUnit ? r.BaseAmount : Base(r.BaseAmount),
            TaxAmount = Base(r.TaxAmount),
            Treatment = rates.Rates.Treatment,
            OriginalBaseAmount = r.BaseAmount,
            OriginalTaxAmount = r.TaxAmount,
        }).ToList();
        var taxAmount = rows.Sum(r => r.TaxAmount);
        var unitCost = prepared.BaseQty > 0 ? StockCost.PerBaseUnit(taxableValue / prepared.BaseQty) : 0;

        var line = new PurchaseOrderLine
        {
            Id = lineId,
            PurchaseOrderId = purchase.Id,
            ProductId = prepared.Product.Id,
            ProductName = prepared.Product.Name, // PD-D27: frozen display name
            ProductUnitId = prepared.Unit.Id,
            UnitId = prepared.Unit.UnitId,
            UnitCode = prepared.Unit.Unit.ShortCode,
            Qty = prepared.Input.Qty,
            ConversionFactorToBase = prepared.Unit.ConversionFactorToBase,
            BaseQty = prepared.BaseQty,
            Rate = rateToBase == 1m ? prepared.Input.Rate : Math.Round(prepared.Input.Rate * rateToBase, 4, MidpointRounding.AwayFromZero),
            Mrp = prepared.Input.Mrp, // R3a: as entered per purchase unit, base currency (E8): never converted by the rate
            TaxId = rates.MirrorTaxId, // the purchase profile's mirror tax: keeps the TP-2 build and the T25 "used version" check working
            TaxRatePercent = calc.TaxRatePercent,
            OtherCharges = otherCharges,
            Discount = lineDiscount,
            TaxableValue = taxableValue,
            TaxAmount = taxAmount,
            LineTotal = taxableValue + taxAmount,
            UnitCost = unitCost,
            TaxProfileId = rates.Rates.ProfileId,
            TaxProfileVersionId = rates.Rates.VersionId,
            PlaceOfSupply = place,
            HsnCode = rates.HsnCode,
            PriceIncludesTax = input.RatesIncludeTax,
            BillDiscountShare = billDiscountShare,
            BillChargeShare = billChargeShare,
            OriginalRate = prepared.Input.Rate,
            OriginalDiscount = calc.LineDiscount,
            OriginalOtherCharges = calc.OtherCharges,
            OriginalBillDiscountShare = calc.BillDiscountShare,
            OriginalBillChargeShare = calc.BillChargeShare,
            OriginalTaxableValue = calc.Taxable,
            OriginalTaxAmount = calc.TaxTotal,
            OriginalLineTotal = calc.LineTotal,
        };
        foreach (var row in rows) line.Taxes.Add(row);
        return line;
    }

    private void ApplyPurchaseLineToStock(PurchaseOrderLine line, StockItem stockItem, string purchaseNo, DateOnly receivedDate, string? supplierBatchNumber, Guid userId)
    {
        var batch = new PurchaseBatch
        {
            Id = Guid.NewGuid(),
            PurchaseOrderLineId = line.Id,
            ProductId = line.ProductId,
            SupplierBatchNumber = supplierBatchNumber,
            ReceivedDate = receivedDate,
            PurchasedBaseQty = line.BaseQty,
            UnitCost = line.UnitCost,
            Mrp = line.Mrp,
            MrpUnitFactor = line.Mrp is null ? null : line.ConversionFactorToBase,
        };
        db.PurchaseBatches.Add(batch);

        db.StockMovements.Add(MovementSnapshot.Apply(new StockMovement
        {
            Id = Guid.NewGuid(),
            ProductId = line.ProductId,
            StockLocationId = stockItem.StockLocationId,
            PurchaseBatchId = batch.Id,
            Type = StockMovementType.Purchase,
            QuantityBaseUnits = line.BaseQty,
            ReferenceType = "PurchaseOrder",
            ReferenceId = line.PurchaseOrderId,
            ReferenceNo = purchaseNo,
            UserId = userId,
        }, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, line.Qty));

        StockPosting.Receive(db, stockItem, batch, line.BaseQty, line.UnitCost);
    }
}

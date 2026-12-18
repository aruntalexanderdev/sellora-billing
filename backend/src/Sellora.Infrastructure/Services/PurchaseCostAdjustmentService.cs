using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// R3c late landed cost (docs/features/r3c-margin-tools.md, "Late charge"): a charge that reaches the business after receipt re-costs the stock of the purchase's batches that is still
/// held, and the share of units already sold or returned becomes a cost variance (history is never recomputed). Value only: base currency, no tax rows, no payable (DQ2), no stock
/// movement (DQ3). Lock order (same as sales and returns): purchase row, products KEY SHARE, locations KEY SHARE, StockItems, then the balances are read again.
/// </summary>
public class PurchaseCostAdjustmentService(SelloraDbContext db, IBusinessClock? businessClock = null) : IPurchaseCostAdjustmentService
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);

    private const string StockMoved = "Stock moved while saving; try again.";

    /// <summary>One batch's share of a document: its allocation, increment and the stock it lands on.</summary>
    private sealed record BatchPlan(
        PurchaseOrderLine Line, PurchaseBatch Batch, decimal Allocated, decimal Increment, decimal UnitCostBefore, decimal UnitCostAfter,
        IReadOnlyList<(Guid LocationId, decimal Qty, decimal Value)> Locations, decimal Remaining, decimal Capitalised)
    {
        public decimal Variance => Allocated - Capitalised;
        public decimal SoldOrReturned => Math.Max(0m, Batch.PurchasedBaseQty - Remaining);
    }

    // ------------------------------------------------------------------ preview

    public async Task<CostAdjustmentPreview?> PreviewAsync(Guid purchaseOrderId, CostAdjustmentInput input, CancellationToken ct = default)
    {
        var purchase = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(p => p.Id == purchaseOrderId, ct);
        if (purchase is null) return null;
        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);
        EnsureNotCancelled(purchase);

        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;
        var charges = await ResolveChargesAsync(input.Charges, basePrecision, ct);
        var lines = await LoadLinesAsync(purchase.Id, tracked: false, ct);
        var batchIds = lines.Select(l => l.Batch!.Id).ToList();
        var balances = await db.BatchLocationBalances.AsNoTracking().Where(b => batchIds.Contains(b.PurchaseBatchId)).ToListAsync(ct);

        var (_, perLine) = Allocate(lines, charges, basePrecision);
        var plan = Plan(lines, perLine, balances);
        return new CostAdjustmentPreview(
            plan.Sum(p => p.Allocated), plan.Sum(p => p.Capitalised), plan.Sum(p => p.Variance),
            plan.Select(p => new CostAdjustmentPreviewLine(
                p.Line.Id, p.Line.ProductId, p.Line.ProductName ?? "", p.Batch.Id, p.Batch.InternalBatchNo, p.Allocated, p.Batch.PurchasedBaseQty, p.Remaining,
                p.UnitCostBefore, p.Increment, p.Capitalised, p.Variance)).ToList());
    }

    // ------------------------------------------------------------------ create

    public async Task<PurchaseCostAdjustment?> CreateAsync(Guid purchaseOrderId, CostAdjustmentInput input, Guid userId, CancellationToken ct = default)
    {
        var reason = Reason(input.Reason);
        await using var tx = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.PurchaseCostAdjustment, input.IdempotencyKey, ct) is { } existingId)
        {
            var replayed = await db.PurchaseCostAdjustments.Include(a => a.Lines).SingleOrDefaultAsync(a => a.Id == existingId, ct)
                ?? throw new DomainValidationException("idempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
            if (replayed.PurchaseOrderId != purchaseOrderId)
            {
                throw new DomainValidationException("idempotencyKey", "This Idempotency-Key was already used for a different purchase. Use a new key.");
            }
            return replayed;
        }

        var purchase = await LockPurchaseAsync(purchaseOrderId, ct);
        if (purchase is null) return null;
        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);
        EnsureNotCancelled(purchase);

        var today = await clock.TodayAsync(purchase.BranchId, ct);
        if (input.AdjustmentDate is not { } date) throw new DomainValidationException("adjustmentDate", "Enter the date of the charge.");
        if (date < purchase.PurchaseDate) throw new DomainValidationException("adjustmentDate", "The date cannot be before the purchase date.");
        if (date > today.AddDays(1)) throw new DomainValidationException("adjustmentDate", "The date cannot be in the future.");

        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;
        var charges = await ResolveChargesAsync(input.Charges, basePrecision, ct);
        var branch = await db.Branches.SingleAsync(b => b.Id == purchase.BranchId, ct);
        var adjustmentNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.LandedCostAdjustment, branch, ct);

        var lines = await LoadLinesAsync(purchase.Id, tracked: false, ct);
        var (items, balances) = await LockStockAsync(lines, ct);
        // The batches are read again under the locks, so the costs and balances below are current.
        lines = await LoadLinesAsync(purchase.Id, tracked: true, ct);

        var (perCharge, perLine) = Allocate(lines, charges, basePrecision);
        var plan = Plan(lines, perLine, balances);

        var adjustment = new PurchaseCostAdjustment
        {
            Id = Guid.NewGuid(),
            BranchId = purchase.BranchId,
            PurchaseOrderId = purchase.Id,
            AdjustmentNo = adjustmentNo,
            Kind = PurchaseCostAdjustmentKind.Charge,
            AdjustmentDate = date,
            Reason = reason,
            TotalAmount = plan.Sum(p => p.Allocated),
            CapitalisedAmount = plan.Sum(p => p.Capitalised),
            VarianceAmount = plan.Sum(p => p.Variance),
            CreatedByUserId = userId,
        };

        for (var c = 0; c < charges.Count; c++)
        {
            var charge = new PurchaseCharge
            {
                Id = Guid.NewGuid(),
                PurchaseOrderId = purchase.Id,
                CostAdjustment = adjustment,
                CostAdjustmentId = adjustment.Id,
                ChargeTypeId = charges[c].TypeId,
                ChargeTypeName = charges[c].TypeName,
                Amount = charges[c].Amount,
                AllocationBasis = charges[c].Basis,
                SupplierBillRef = charges[c].SupplierBillRef,
                SortOrder = (short)c,
            };
            for (var l = 0; l < lines.Count; l++)
            {
                charge.Allocations.Add(new PurchaseChargeAllocation { Id = Guid.NewGuid(), PurchaseChargeId = charge.Id, PurchaseOrderLineId = lines[l].Id, Amount = perCharge[c][l] });
            }
            db.PurchaseCharges.Add(charge);
        }

        foreach (var p in plan)
        {
            foreach (var (locationId, qty, value) in p.Locations)
            {
                adjustment.Lines.Add(new PurchaseCostAdjustmentLine
                {
                    Id = Guid.NewGuid(), PurchaseOrderLineId = p.Line.Id, PurchaseBatchId = p.Batch.Id, ProductId = p.Line.ProductId, StockLocationId = locationId,
                    BaseQty = qty, UnitCostBefore = p.UnitCostBefore, UnitCostAfter = p.UnitCostAfter, ValueChange = value,
                });
                StockPosting.Revalue(items[(locationId, p.Line.ProductId)], value);
            }
            // The row of the batch's sold or returned remainder carries the allocation; its value change is what was not capitalised.
            adjustment.Lines.Add(new PurchaseCostAdjustmentLine
            {
                Id = Guid.NewGuid(), PurchaseOrderLineId = p.Line.Id, PurchaseBatchId = p.Batch.Id, ProductId = p.Line.ProductId, StockLocationId = null,
                AllocatedAmount = p.Allocated, BaseQty = p.SoldOrReturned, UnitCostBefore = p.UnitCostBefore, UnitCostAfter = p.UnitCostAfter, ValueChange = p.Variance,
            });
            p.Batch.UnitCost = p.UnitCostAfter;
            if (p.Variance != 0m)
            {
                db.CostVariances.Add(new CostVariance
                {
                    Id = Guid.NewGuid(), BranchId = purchase.BranchId, ProductId = p.Line.ProductId, PurchaseBatchId = p.Batch.Id, SourceType = CostVarianceSourceType.LandedCost,
                    SourceId = adjustment.Id, SourceNo = adjustment.AdjustmentNo, BaseQty = p.SoldOrReturned, Amount = p.Variance, UserId = userId,
                });
            }
        }

        db.PurchaseCostAdjustments.Add(adjustment);
        AuditLog.Append(db, userId, null, MarginAuditActions.CostAdjustmentPosted, MarginAuditTargets.PurchaseCostAdjustment, adjustment.Id, reason, null, new
        {
            adjustmentNo, purchaseId = purchase.Id, purchaseNo = purchase.PurchaseNo, total = adjustment.TotalAmount, capitalised = adjustment.CapitalisedAmount, variance = adjustment.VarianceAmount,
            charges = charges.Select(c => new { type = c.TypeName, amount = c.Amount, basis = c.Basis.ToString() }),
        });
        Idempotency.Record(db, userId, Idempotency.PurchaseCostAdjustment, input.IdempotencyKey, adjustment.Id);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return adjustment;
    }

    // ------------------------------------------------------------------ reverse

    public async Task<PurchaseCostAdjustment?> ReverseAsync(Guid adjustmentId, string? reasonText, Guid userId, CancellationToken ct = default)
    {
        var reason = Reason(reasonText);
        var purchaseId = await db.PurchaseCostAdjustments.AsNoTracking().Where(a => a.Id == adjustmentId).Select(a => (Guid?)a.PurchaseOrderId).SingleOrDefaultAsync(ct);
        if (purchaseId is null) return null;

        await using var tx = await StockLocks.BeginAsync(db, ct);
        var purchase = await LockPurchaseAsync(purchaseId.Value, ct);
        if (purchase is null) return null;
        BranchRules.EnsureCanAccessDocument(db, purchase.BranchId);

        // Read only after the purchase lock: a concurrent reversal has committed by now.
        var original = await db.PurchaseCostAdjustments.Include(a => a.Lines).SingleAsync(a => a.Id == adjustmentId, ct);
        if (original.Kind != PurchaseCostAdjustmentKind.Charge)
        {
            throw new DomainValidationException("adjustmentId", "Only a charge document can be reversed.");
        }
        if (original.ReversedAt is not null || await db.PurchaseCostAdjustments.AnyAsync(a => a.ReversesAdjustmentId == original.Id, ct))
        {
            throw new DomainValidationException("adjustmentId", $"{original.AdjustmentNo} has already been reversed.");
        }

        var branch = await db.Branches.SingleAsync(b => b.Id == purchase.BranchId, ct);
        var adjustmentNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.LandedCostAdjustment, branch, ct);

        var lines = await LoadLinesAsync(purchase.Id, tracked: false, ct);
        var touched = lines.Where(l => original.Lines.Any(x => x.PurchaseBatchId == l.Batch!.Id)).ToList();
        var (items, balances) = await LockStockAsync(touched, ct);
        lines = await LoadLinesAsync(purchase.Id, tracked: true, ct);
        touched = lines.Where(l => original.Lines.Any(x => x.PurchaseBatchId == l.Batch!.Id)).ToList();

        var today = await clock.TodayAsync(purchase.BranchId, ct);
        var reversal = new PurchaseCostAdjustment
        {
            Id = Guid.NewGuid(),
            BranchId = purchase.BranchId,
            PurchaseOrderId = purchase.Id,
            AdjustmentNo = adjustmentNo,
            Kind = PurchaseCostAdjustmentKind.Reversal,
            ReversesAdjustmentId = original.Id,
            AdjustmentDate = today < purchase.PurchaseDate ? purchase.PurchaseDate : today,
            Reason = reason,
            CreatedByUserId = userId,
        };

        decimal total = 0m, capitalised = 0m;
        foreach (var line in touched)
        {
            var batch = line.Batch!;
            var rows = original.Lines.Where(x => x.PurchaseBatchId == batch.Id).ToList();
            var allocated = rows.Where(x => x.StockLocationId is null).Sum(x => x.AllocatedAmount ?? 0m);
            var increment = rows.Where(x => x.StockLocationId is not null).Select(x => x.UnitCostAfter - x.UnitCostBefore).FirstOrDefault();

            // Whatever stock of the batch remains now takes the stored increment off; the rest of the allocation is the (balancing) variance.
            var remaining = balances.Where(b => b.PurchaseBatchId == batch.Id && b.RemainingBaseQty > 0).OrderBy(b => b.StockLocationId).ToList();
            var before = batch.UnitCost;
            if (before < increment && remaining.Count > 0)
            {
                throw new DomainValidationException("adjustmentId", "This batch's cost has changed too much to reverse this adjustment.");
            }
            var after = before - increment;
            decimal batchCapitalised = 0m;
            foreach (var b in remaining)
            {
                var value = -StockCost.Money(b.RemainingBaseQty * increment);
                reversal.Lines.Add(new PurchaseCostAdjustmentLine
                {
                    Id = Guid.NewGuid(), PurchaseOrderLineId = line.Id, PurchaseBatchId = batch.Id, ProductId = line.ProductId, StockLocationId = b.StockLocationId,
                    BaseQty = b.RemainingBaseQty, UnitCostBefore = before, UnitCostAfter = after, ValueChange = value,
                });
                StockPosting.Revalue(items[(b.StockLocationId, line.ProductId)], value);
                batchCapitalised += value;
            }
            var batchVariance = -allocated - batchCapitalised;
            reversal.Lines.Add(new PurchaseCostAdjustmentLine
            {
                Id = Guid.NewGuid(), PurchaseOrderLineId = line.Id, PurchaseBatchId = batch.Id, ProductId = line.ProductId, StockLocationId = null,
                AllocatedAmount = -allocated, BaseQty = Math.Max(0m, batch.PurchasedBaseQty - remaining.Sum(b => b.RemainingBaseQty)), UnitCostBefore = before, UnitCostAfter = after, ValueChange = batchVariance,
            });
            batch.UnitCost = after;
            total -= allocated;
            capitalised += batchCapitalised;
            if (batchVariance != 0m)
            {
                db.CostVariances.Add(new CostVariance
                {
                    Id = Guid.NewGuid(), BranchId = purchase.BranchId, ProductId = line.ProductId, PurchaseBatchId = batch.Id, SourceType = CostVarianceSourceType.LandedCostReversal,
                    SourceId = reversal.Id, SourceNo = reversal.AdjustmentNo, BaseQty = Math.Max(0m, batch.PurchasedBaseQty - remaining.Sum(b => b.RemainingBaseQty)), Amount = batchVariance, UserId = userId,
                });
            }
        }
        reversal.TotalAmount = total;
        reversal.CapitalisedAmount = capitalised;
        reversal.VarianceAmount = total - capitalised;

        // The charges of the reversed document come back negated, with their allocations.
        var originalCharges = await db.PurchaseCharges.Include(c => c.Allocations).Where(c => c.CostAdjustmentId == original.Id).OrderBy(c => c.SortOrder).ToListAsync(ct);
        foreach (var charge in originalCharges)
        {
            var copy = new PurchaseCharge
            {
                Id = Guid.NewGuid(), PurchaseOrderId = purchase.Id, CostAdjustment = reversal, CostAdjustmentId = reversal.Id, ChargeTypeId = charge.ChargeTypeId,
                ChargeTypeName = charge.ChargeTypeName, Amount = -charge.Amount, AllocationBasis = charge.AllocationBasis, SupplierBillRef = charge.SupplierBillRef, SortOrder = charge.SortOrder,
            };
            foreach (var a in charge.Allocations)
            {
                copy.Allocations.Add(new PurchaseChargeAllocation { Id = Guid.NewGuid(), PurchaseChargeId = copy.Id, PurchaseOrderLineId = a.PurchaseOrderLineId, Amount = -a.Amount });
            }
            db.PurchaseCharges.Add(copy);
        }

        original.ReversedAt = DateTimeOffset.UtcNow;
        db.PurchaseCostAdjustments.Add(reversal);
        AuditLog.Append(db, userId, null, MarginAuditActions.CostAdjustmentReversed, MarginAuditTargets.PurchaseCostAdjustment, original.Id, reason, null, new
        {
            adjustmentNo = original.AdjustmentNo, reversalNo = reversal.AdjustmentNo, purchaseId = purchase.Id, purchaseNo = purchase.PurchaseNo,
            total = reversal.TotalAmount, capitalised = reversal.CapitalisedAmount, variance = reversal.VarianceAmount,
        });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return reversal;
    }

    // ------------------------------------------------------------------ shared

    private sealed record ResolvedCharge(Guid TypeId, string TypeName, decimal Amount, AllocationBasis Basis, string? SupplierBillRef);

    private static string Reason(string? reason)
    {
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text)) throw new DomainValidationException("reason", "A reason is required.");
        if (text.Length > 300) throw new DomainValidationException("reason", "The reason must be at most 300 characters.");
        return text;
    }

    private static void EnsureNotCancelled(PurchaseOrder purchase)
    {
        if (purchase.Status == PurchaseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This purchase is cancelled, so no landed cost can be added to it.");
        }
    }

    private async Task<PurchaseOrder?> LockPurchaseAsync(Guid purchaseOrderId, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.PurchaseOrders
                .FromSqlInterpolated($"SELECT * FROM \"PurchaseOrders\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {purchaseOrderId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.PurchaseOrders.SingleOrDefaultAsync(p => p.Id == purchaseOrderId, ct);

    private async Task<List<PurchaseOrderLine>> LoadLinesAsync(Guid purchaseId, bool tracked, CancellationToken ct)
    {
        var query = db.PurchaseOrderLines.Include(l => l.Batch).Where(l => l.PurchaseOrderId == purchaseId).OrderBy(l => l.Id).AsQueryable();
        if (!tracked) query = query.AsNoTracking();
        var lines = await query.ToListAsync(ct);
        if (lines.Any(l => l.Batch is null)) throw new InvalidOperationException($"A line of purchase {purchaseId} has no batch.");
        return lines;
    }

    // Charges as entered: a known active type, an amount above zero within the base currency's decimals.
    private async Task<IReadOnlyList<ResolvedCharge>> ResolveChargesAsync(IReadOnlyList<CostAdjustmentChargeInput>? requested, int basePrecision, CancellationToken ct)
    {
        if (requested is not { Count: > 0 }) throw new DomainValidationException("charges", "Add at least one charge.");
        var ids = requested.Select(c => c.ChargeTypeId).Distinct().ToList();
        var types = await db.PurchaseChargeTypes.AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var errors = new List<FieldError>();
        var resolved = new List<ResolvedCharge>(requested.Count);
        for (var i = 0; i < requested.Count; i++)
        {
            var charge = requested[i];
            if (!types.TryGetValue(charge.ChargeTypeId, out var type) || !type.IsActive)
            {
                errors.Add(new FieldError($"charges[{i}].chargeTypeId", "Select a valid, active charge type."));
                continue;
            }
            if (charge.Amount <= 0) errors.Add(new FieldError($"charges[{i}].amount", "A charge must be greater than zero."));
            else if (charge.Amount > TaxCalculator.MaxAmount) errors.Add(new FieldError($"charges[{i}].amount", "The charge is too large."));
            else if (TaxMoney.Round(charge.Amount, basePrecision) != charge.Amount) errors.Add(new FieldError($"charges[{i}].amount", $"A charge can have at most {basePrecision} decimal places."));
            if (!Enum.IsDefined(charge.AllocationBasis)) errors.Add(new FieldError($"charges[{i}].allocationBasis", "Select a valid allocation basis."));
            var reference = string.IsNullOrWhiteSpace(charge.SupplierBillRef) ? null : charge.SupplierBillRef.Trim();
            if (reference is { Length: > 60 }) errors.Add(new FieldError($"charges[{i}].supplierBillRef", "The supplier bill reference can be at most 60 characters."));
            resolved.Add(new ResolvedCharge(type.Id, type.Name, charge.Amount, charge.AllocationBasis, reference));
        }
        if (errors.Count > 0) throw new DomainValidationException(errors);
        return resolved;
    }

    // Spreads every charge over the lines on its own basis (value: taxable value without the charge shares it already carries; quantity: base quantity; all-zero: equal).
    private static (List<decimal[]> PerCharge, decimal[] PerLine) Allocate(IReadOnlyList<PurchaseOrderLine> lines, IReadOnlyList<ResolvedCharge> charges, int precision)
    {
        var valueWeights = lines.Select(l => Math.Max(0m, l.TaxableValue - l.BillChargeShare - l.OtherCharges)).ToArray();
        var quantityWeights = lines.Select(l => l.BaseQty).ToArray();
        var perCharge = new List<decimal[]>(charges.Count);
        var perLine = new decimal[lines.Count];
        foreach (var charge in charges)
        {
            var weights = charge.Basis == AllocationBasis.Quantity ? quantityWeights : valueWeights;
            if (weights.Sum() <= 0m) weights = weights.Select(_ => 1m).ToArray();
            var shares = TaxCalculator.Spread(charge.Amount, weights, precision, capByWeight: false);
            perCharge.Add(shares);
            for (var i = 0; i < shares.Length; i++) perLine[i] += shares[i];
        }
        return (perCharge, perLine);
    }

    // Per batch: increment = allocation / purchased base quantity, applied to the stock still held; nothing held = no cost change and the whole allocation is variance.
    private static List<BatchPlan> Plan(IReadOnlyList<PurchaseOrderLine> lines, decimal[] perLine, IReadOnlyList<BatchLocationBalance> balances)
    {
        var plan = new List<BatchPlan>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var batch = lines[i].Batch!;
            var held = balances.Where(b => b.PurchaseBatchId == batch.Id && b.RemainingBaseQty > 0).OrderBy(b => b.StockLocationId).ToList();
            var remaining = held.Sum(b => b.RemainingBaseQty);
            var increment = remaining > 0 && batch.PurchasedBaseQty > 0 ? StockCost.PerBaseUnit(perLine[i] / batch.PurchasedBaseQty) : 0m;
            var locations = held.Select(b => (b.StockLocationId, b.RemainingBaseQty, StockCost.Money(b.RemainingBaseQty * increment))).ToList();
            plan.Add(new BatchPlan(lines[i], batch, perLine[i], increment, batch.UnitCost, batch.UnitCost + increment, locations, remaining, locations.Sum(l => l.Item3)));
        }
        return plan;
    }

    // Lock order after the purchase row: products KEY SHARE, the locations the batches ever sat at (KEY SHARE), their StockItems (FOR UPDATE), then the balances again.
    // A balance at a location that was not locked means stock moved in between: refuse. Returns the tracked, locked StockItems and the current balances.
    private async Task<(IReadOnlyDictionary<(Guid LocationId, Guid ProductId), StockItem> Items, List<BatchLocationBalance> Balances)> LockStockAsync(
        IReadOnlyList<PurchaseOrderLine> lines, CancellationToken ct)
    {
        var batchIds = lines.Select(l => l.Batch!.Id).ToList();
        var productOf = lines.ToDictionary(l => l.Batch!.Id, l => l.ProductId);
        await StockLocks.LockProductsKeyShareAsync(db, lines.Select(l => l.ProductId), ct);

        var first = await db.BatchLocationBalances.AsNoTracking().Where(b => batchIds.Contains(b.PurchaseBatchId)).ToListAsync(ct);
        var locationIds = first.Select(b => b.StockLocationId).Distinct().ToList();
        var keys = first.Select(b => (b.StockLocationId, productOf[b.PurchaseBatchId])).Distinct().ToList();
        await StockLocks.LockLocationsKeyShareAsync(db, locationIds, ct);
        await StockLocks.LockStockItemsAsync(db, keys, ct);

        var balances = await db.BatchLocationBalances.AsNoTracking().Where(b => batchIds.Contains(b.PurchaseBatchId)).ToListAsync(ct);
        var locked = keys.ToHashSet();
        if (balances.Any(b => !locked.Contains((b.StockLocationId, productOf[b.PurchaseBatchId])))) throw new DomainValidationException("Status", StockMoved);

        var wantedLocations = keys.Select(k => k.StockLocationId).Distinct().ToList();
        var wantedProducts = keys.Select(k => k.Item2).Distinct().ToList();
        var items = (await db.StockItems.Where(s => wantedLocations.Contains(s.StockLocationId) && wantedProducts.Contains(s.ProductId)).ToListAsync(ct))
            .Where(s => locked.Contains((s.StockLocationId, s.ProductId)))
            .ToDictionary(s => (s.StockLocationId, s.ProductId));
        if (balances.Any(b => b.RemainingBaseQty > 0 && !items.ContainsKey((b.StockLocationId, productOf[b.PurchaseBatchId]))))
        {
            throw new InvalidOperationException("A batch holds stock at a location without a stock item.");
        }
        return (items, balances);
    }
}

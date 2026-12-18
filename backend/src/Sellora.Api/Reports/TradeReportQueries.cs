using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Reports;

internal sealed record SalesReportFilter(string? Search, PaymentMethod? PaymentMethod, DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId);
internal sealed record AboveMrpReportFilter(string? Search, Guid? UserId, DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId);
internal sealed record ProfitReportFilter(DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId);
internal sealed record PurchaseReportFilter(string? Search, Guid? SupplierId, DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId);

/// <summary>Sales, purchases and profit report queries (PD-D49), shared by the screen endpoints and the report print endpoints. Branch authorisation is the caller's job.</summary>
internal sealed class TradeReportQueries(SelloraDbContext db)
{
    private IQueryable<SalesInvoice> SalesQuery(SalesReportFilter f)
    {
        var query = db.SalesInvoices.Include(i => i.Customer).AsQueryable();
        if (f.BranchId is not null) query = query.Where(i => i.BranchId == f.BranchId);

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(i => i.InvoiceNo.ToLower().Contains(s) || i.Customer.Name.ToLower().Contains(s)
                || i.Lines.Any(l => l.Product.Name.ToLower().Contains(s) || l.Product.Sku.ToLower().Contains(s)));
        }
        if (f.PaymentMethod is not null) query = query.Where(i => i.PaymentMethod == f.PaymentMethod);
        if (f.DateFrom is not null) query = query.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(i => i.InvoiceDate <= f.DateTo);
        return query;
    }

    /// <summary>R3a: lines saved above their MRP, newest first. Invoice visibility follows the branch filter of <c>SalesInvoices</c>; cancelled invoices are listed with their status.</summary>
    public async Task<PagedResult<AboveMrpSalesRowDto>> AboveMrpSalesAsync(AboveMrpReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var invoices = db.SalesInvoices.AsQueryable();
        if (f.BranchId is not null) invoices = invoices.Where(i => i.BranchId == f.BranchId);
        if (f.UserId is not null) invoices = invoices.Where(i => i.CreatedByUserId == f.UserId);
        if (f.DateFrom is not null) invoices = invoices.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) invoices = invoices.Where(i => i.InvoiceDate <= f.DateTo);

        var query = invoices.SelectMany(i => i.Lines.Where(l => l.AboveMrp), (i, l) => new { Invoice = i, Line = l });
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(x => x.Invoice.InvoiceNo.ToLower().Contains(s) || (x.Line.ProductName ?? x.Line.Product.Name).ToLower().Contains(s) || x.Line.Product.Sku.ToLower().Contains(s));
        }

        var total = await query.CountAsync(ct);
        var ordered = query.OrderByDescending(x => x.Invoice.InvoiceDate).ThenByDescending(x => x.Invoice.InvoiceNo).ThenBy(x => x.Line.Id);
        var paged = paging.All ? ordered : ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var rows = await paged.Select(x => new
        {
            x.Invoice.Id, x.Invoice.InvoiceNo, x.Invoice.InvoiceDate, x.Invoice.BranchId,
            UserName = x.Invoice.CreatedByUser.FirstName + " " + x.Invoice.CreatedByUser.LastName,
            ProductName = x.Line.ProductName ?? x.Line.Product.Name, x.Line.UnitCode, x.Line.Qty,
            Mrp = x.Line.Mrp ?? 0m, Price = x.Line.MrpCheckUnitPrice ?? x.Line.UnitPrice, x.Line.AboveMrpReason, x.Invoice.Status,
        }).ToListAsync(ct);

        var labels = await BranchLabels.LoadAsync(db, ct);
        var items = rows.Select(r => new AboveMrpSalesRowDto(
            r.Id, r.InvoiceNo, r.InvoiceDate, labels.Name(r.BranchId) ?? "", r.UserName.Trim(), r.ProductName, r.UnitCode, r.Qty, r.Mrp, r.Price,
            Math.Max(0m, r.Price - r.Mrp), Math.Max(0m, r.Price - r.Mrp) * r.Qty, r.AboveMrpReason, r.Status)).ToList(); // Mrp is truncated, so a flagged line can show a tiny negative: clamp to 0
        return paging.All ? new PagedResult<AboveMrpSalesRowDto>(items, total, 1, total) : new PagedResult<AboveMrpSalesRowDto>(items, total, paging.Page, paging.PageSize);
    }

    public Task<int> CountSalesAsync(SalesReportFilter f, CancellationToken ct) => SalesQuery(f).CountAsync(ct);

    public async Task<PagedResult<SalesReportRowDto>> SalesAsync(SalesReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var query = SalesQuery(f);
        var total = await query.CountAsync(ct);
        IQueryable<SalesInvoice> ordered = query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.InvoiceNo);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(i => new SalesReportRowDto(
                i.Id, i.InvoiceNo, i.InvoiceDate, i.Customer.Name,
                i.Subtotal, i.TaxTotal, i.DiscountTotal, i.GrandTotal, i.PaidAmount, i.DueAmount, i.Status, i.BranchId, null, null,
                i.TaxableTotal ?? i.Subtotal - i.DiscountTotal)) // NULL on history (TP-4)
            .ToListAsync(ct);

        // Tax by component kind: one grouped query for the page. A row with no component (legacy) counts as Other; zero rows (non-taxable) add nothing.
        var pageIds = items.Select(i => i.Id).ToList();
        var byKind = (await db.SalesInvoiceLineTaxes.Where(t => pageIds.Contains(t.Line.SalesInvoiceId) && t.TaxAmount != 0m)
                .GroupBy(t => new { t.Line.SalesInvoiceId, Kind = t.TaxComponentId == null ? TaxComponentKind.Other : t.Kind })
                .Select(g => new { g.Key.SalesInvoiceId, g.Key.Kind, Amount = g.Sum(t => t.TaxAmount) })
                .ToListAsync(ct))
            .GroupBy(x => x.SalesInvoiceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<SalesReportTaxDto>)g.OrderBy(x => x.Kind).Select(x => new SalesReportTaxDto(x.Kind, x.Amount)).ToList());

        var labels = await BranchLabels.LoadAsync(db, ct);
        items = items.Select(i => i with
        {
            BranchCode = labels.Code(i.BranchId), BranchName = labels.Name(i.BranchId),
            TaxByKind = byKind.GetValueOrDefault(i.Id) ?? [],
        }).ToList();

        return paging.All ? new PagedResult<SalesReportRowDto>(items, total, 1, total) : new PagedResult<SalesReportRowDto>(items, total, paging.Page, paging.PageSize);
    }

    public async Task<ProfitSummaryDto> ProfitAsync(ProfitReportFilter f, CancellationToken ct)
    {
        var query = db.SalesInvoices.Where(i => i.Status == SalesStatus.Completed).AsQueryable();
        if (f.BranchId is not null) query = query.Where(i => i.BranchId == f.BranchId);
        if (f.DateFrom is not null) query = query.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(i => i.InvoiceDate <= f.DateTo);

        var invoiceCount = await query.CountAsync(ct);
        // Summed in SQL (no line is loaded into memory), so the report costs the same for 5 and 500,000 invoices.
        var lines = query.SelectMany(i => i.Lines);
        var lineRevenue = await lines.SumAsync(l => l.TaxableValue, ct);
        var lineCogs = await lines.SumAsync(l => l.CostOfGoodsSold, ct);

        // Returned goods come off both sides: their pre-tax value leaves revenue and their cost leaves COGS.
        var returnedLines = db.SalesReturnLines.Where(l => query.Any(i => i.Id == l.SalesReturn.SalesInvoiceId));
        var returnedRevenue = await returnedLines.SumAsync(l => l.TaxableValue, ct);
        var returnedCost = await returnedLines.SumAsync(l => l.CostRestored, ct);

        var salesRevenue = lineRevenue - returnedRevenue;
        var cogs = lineCogs - returnedCost;
        var grossProfit = salesRevenue - cogs;
        var grossMarginPercent = salesRevenue > 0 ? Math.Round(grossProfit / salesRevenue * 100, 2) : (decimal?)null;
        var costVariance = await (await new MarginReportQueries(db).VarianceQueryAsync(f.DateFrom, f.DateTo, f.BranchId, ct)).SumAsync(v => (decimal?)v.Amount, ct) ?? 0m;

        // R1 (D2): the Company view (no single-branch filter) is branch-wise: one line per branch, grouped in SQL. A branch-assigned member
        // gets the lines without a combined figure (IncludesTotal = false); an all-branch member gets both.
        if (!db.BranchContext.IsCompanyScope || f.BranchId is not null)
            return new ProfitSummaryDto(f.DateFrom, f.DateTo, invoiceCount, salesRevenue, cogs, grossProfit, grossMarginPercent, f.BranchId, CostVariance: costVariance);

        var counts = await query.GroupBy(i => i.BranchId).Select(g => new { BranchId = g.Key, Count = g.Count() }).ToListAsync(ct);
        var lineSums = await query.SelectMany(i => i.Lines.Select(l => new { i.BranchId, l.TaxableValue, l.CostOfGoodsSold }))
            .GroupBy(x => x.BranchId)
            .Select(g => new { BranchId = g.Key, Revenue = g.Sum(x => x.TaxableValue), Cogs = g.Sum(x => x.CostOfGoodsSold) })
            .ToListAsync(ct);
        var returnSums = await returnedLines
            .GroupBy(l => l.SalesReturn.SalesInvoice.BranchId)
            .Select(g => new { BranchId = g.Key, Revenue = g.Sum(l => l.TaxableValue), Cost = g.Sum(l => l.CostRestored) })
            .ToListAsync(ct);

        var labels = await BranchLabels.LoadAsync(db, ct);
        var branches = counts.Select(c =>
            {
                var sold = lineSums.FirstOrDefault(x => x.BranchId == c.BranchId);
                var back = returnSums.FirstOrDefault(x => x.BranchId == c.BranchId);
                var revenue = (sold?.Revenue ?? 0m) - (back?.Revenue ?? 0m);
                var cost = (sold?.Cogs ?? 0m) - (back?.Cost ?? 0m);
                return new ProfitBranchLineDto(c.BranchId, labels.Code(c.BranchId), labels.Name(c.BranchId), c.Count,
                    revenue, cost, revenue - cost, revenue > 0 ? Math.Round((revenue - cost) / revenue * 100, 2) : null);
            })
            .OrderBy(b => b.BranchCode, StringComparer.Ordinal)
            .ToList();
        var includesTotal = db.BranchContext.AllowedBranchIds is null;
        return includesTotal
            ? new ProfitSummaryDto(f.DateFrom, f.DateTo, invoiceCount, salesRevenue, cogs, grossProfit, grossMarginPercent, null, branches, true, costVariance)
            : new ProfitSummaryDto(f.DateFrom, f.DateTo, 0, 0m, 0m, 0m, null, null, branches, false);
    }

    // ------------------------------------------------------------------ purchases

    private IQueryable<PurchaseOrder> PurchasesQuery(PurchaseReportFilter f)
    {
        var query = db.PurchaseOrders.Include(p => p.Supplier).AsQueryable();
        if (f.BranchId is not null) query = query.Where(p => p.BranchId == f.BranchId);

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(p => p.PurchaseNo.ToLower().Contains(s) || p.Supplier.Name.ToLower().Contains(s)
                || p.Lines.Any(l => l.Product.Name.ToLower().Contains(s) || l.Product.Sku.ToLower().Contains(s)));
        }
        if (f.SupplierId is not null) query = query.Where(p => p.SupplierId == f.SupplierId);
        if (f.DateFrom is not null) query = query.Where(p => p.PurchaseDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(p => p.PurchaseDate <= f.DateTo);
        return query;
    }

    public Task<int> CountPurchasesAsync(PurchaseReportFilter f, CancellationToken ct) => PurchasesQuery(f).CountAsync(ct);

    public async Task<PagedResult<PurchaseReportRowDto>> PurchasesAsync(PurchaseReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var query = PurchasesQuery(f);
        var total = await query.CountAsync(ct);
        IQueryable<PurchaseOrder> ordered = query.OrderByDescending(p => p.PurchaseDate).ThenByDescending(p => p.PurchaseNo);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(p => new PurchaseReportRowDto(
                p.Id, p.PurchaseNo, p.PurchaseDate, p.Supplier.Name,
                p.Subtotal, p.TaxTotal, p.OtherChargesTotal, p.GrandTotal, p.PaidAmount, p.DueAmount, p.Status,
                p.Currency.Code, p.OriginalGrandTotal, p.BranchId, null, null,
                p.TaxableTotal ?? p.Subtotal + p.OtherChargesTotal - p.DiscountTotal)) // NULL on history (TP3-Q1)
            .ToListAsync(ct);

        // Tax by component kind: one grouped query for the rows. A row with no component (legacy) counts as Other; zero rows (non-taxable) add nothing.
        var pageIds = items.Select(i => i.Id).ToList();
        var byKind = (await db.PurchaseOrderLineTaxes.Where(t => pageIds.Contains(t.Line.PurchaseOrderId) && t.TaxAmount != 0m)
                .GroupBy(t => new { t.Line.PurchaseOrderId, Kind = t.TaxComponentId == null ? TaxComponentKind.Other : t.Kind })
                .Select(g => new { g.Key.PurchaseOrderId, g.Key.Kind, Amount = g.Sum(t => t.TaxAmount) })
                .ToListAsync(ct))
            .GroupBy(x => x.PurchaseOrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PurchaseReportTaxDto>)g.OrderBy(x => x.Kind).Select(x => new PurchaseReportTaxDto(x.Kind, x.Amount)).ToList());

        var labels = await BranchLabels.LoadAsync(db, ct);
        items = items.Select(i => i with
        {
            BranchCode = labels.Code(i.BranchId), BranchName = labels.Name(i.BranchId),
            TaxByKind = byKind.GetValueOrDefault(i.Id) ?? [],
        }).ToList();

        return paging.All ? new PagedResult<PurchaseReportRowDto>(items, total, 1, total) : new PagedResult<PurchaseReportRowDto>(items, total, paging.Page, paging.PageSize);
    }
}

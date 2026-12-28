using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Validation;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;
using Sellora.Domain.Auth;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

[ApiController]
[Route("api/v1/sales")]
public partial class SalesController(SelloraDbContext db, ISalesService salesService, IEffectivePermissionService effectivePermissions, ITaxResolver? taxResolver = null, IUpiPaymentService? upiPayments = null, TimeProvider? clock = null) : ControllerBase
{
    private readonly ITaxResolver resolver = taxResolver ?? new TaxResolver(db);

    /// <summary>Product/price/stock lookup for the POS cart — kept under the Sales module so a Sales-only
    /// user can bill without needing Inventory permissions.</summary>
    [HttpGet("catalog")]
    [Authorize(Policy = "Sales.Create")]
    public async Task<ActionResult<IReadOnlyList<SaleCatalogProductDto>>> Catalog([FromQuery] string? search, [FromQuery] Guid? stockLocationId = null, CancellationToken ct = default,
        [FromQuery] Guid? categoryId = null, [FromQuery] Guid? subcategoryId = null, [FromQuery] string? category = null, [FromQuery] PriceLevel priceLevel = PriceLevel.Retail)
    {
        if (!Enum.IsDefined(priceLevel)) return BadPriceLevel();
        // Phase 8: availability is read at the selling location (requested, else the working branch's store).
        var location = await ResolveCatalogLocationAsync(stockLocationId, ct);
        if (location.Denied is { } denied) return denied;

        var query = CatalogQuery();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var s = term.ToLower();
            query = query.Where(p => p.Name.ToLower().Contains(s) || p.Sku.ToLower().Contains(s) || (p.Category != null && p.Category.ToLower().Contains(s))
                || p.Units.Any(u => u.IsActive && u.IsSellable && u.Barcode == term));
        }

        if (categoryId is not null) query = query.Where(p => p.CategoryId == categoryId);
        if (subcategoryId is not null) query = query.Where(p => p.SubcategoryId == subcategoryId);
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Category == category); // legacy name filter (FI-D17)

        return Ok(await BuildCatalogItemsAsync(query.OrderBy(p => p.Name).Take(50), location.LocationId, priceLevel, ct));
    }

    /// <summary>Exact barcode match on an active, sellable product unit. Lives under Sales (not Products) so a
    /// cashier holding only Sales.* can scan. Weighed/price-embedded codes are not supported and simply miss.
    /// An unpriced unit is returned with a null price; the POS refuses it.</summary>
    [HttpGet("catalog/by-barcode/{code}")]
    [Authorize(Policy = "Sales.Create")]
    public async Task<ActionResult<SaleBarcodeMatchDto>> CatalogByBarcode(string code, [FromQuery] Guid? stockLocationId = null, CancellationToken ct = default, [FromQuery] PriceLevel priceLevel = PriceLevel.Retail)
    {
        if (!Enum.IsDefined(priceLevel)) return BadPriceLevel();
        var location = await ResolveCatalogLocationAsync(stockLocationId, ct);
        if (location.Denied is { } denied) return denied;

        var term = code.Trim();
        var unit = string.IsNullOrEmpty(term) ? null : await db.ProductUnits.AsNoTracking()
            .Where(u => u.Barcode == term && u.IsActive && u.IsSellable && u.Product.IsActive)
            .Select(u => new { u.Id, u.ProductId })
            .SingleOrDefaultAsync(ct);
        if (unit is null)
        {
            return Problem(statusCode: 404, title: $"No sellable item has barcode {term}.");
        }

        var item = (await BuildCatalogItemsAsync(CatalogQuery().Where(p => p.Id == unit.ProductId), location.LocationId, priceLevel, ct)).Single();
        return Ok(new SaleBarcodeMatchDto(item, unit.Id));
    }

    private IQueryable<Product> CatalogQuery() =>
        db.Products.AsNoTracking().Where(p => p.IsActive)
            .Include(p => p.BaseUnit).Include(p => p.Units.Where(u => u.IsActive && u.IsSellable).OrderBy(u => u.SortOrder)).ThenInclude(u => u.Unit);

    private async Task<List<SaleCatalogProductDto>> BuildCatalogItemsAsync(IQueryable<Product> query, Guid? locationId, PriceLevel priceLevel, CancellationToken ct)
    {
        var products = await query.ToListAsync(ct);
        var productIds = products.Select(p => p.Id).ToList();
        var unitIds = products.SelectMany(p => p.Units).Select(u => u.Id).ToList();

        // One row per (location, product): the key is unique within the single selling location. No location = nothing available.
        var qtyByProduct = locationId is not { } loc
            ? new Dictionary<Guid, decimal>()
            : await db.StockItems
                .Where(s => s.StockLocationId == loc && productIds.Contains(s.ProductId))
                .ToDictionaryAsync(s => s.ProductId, s => s.QuantityOnHand, ct);

        // R3b: the open rows of the active branch and the company, resolved per level by the same PriceResolver the sale uses (no active branch = company prices only, E8).
        // The branch is the one a sale is recorded at (BranchRules.ResolveWorkingBranchAsync), so the catalog and the sale cannot price from different branches.
        Guid? priceBranch;
        try { priceBranch = (await BranchRules.ResolveWorkingBranchAsync(db, ct)).Id; }
        catch (DomainValidationException) { priceBranch = null; } // no usable branch: a sale would be refused too; show company prices
        var openPrices = await PriceResolver.LoadOpenAsync(db, unitIds, priceBranch, ct);

        var subIds = products.Where(p => p.SubcategoryId != null).Select(p => p.SubcategoryId!.Value).Distinct().ToList();
        var subs = subIds.Count == 0 ? new Dictionary<Guid, (string Name, string? Hsn)>()
            : (await db.ProductSubcategories.Where(s => subIds.Contains(s.Id)).Select(s => new { s.Id, s.Name, s.HsnCode }).ToListAsync(ct))
                .ToDictionary(s => s.Id, s => (Name: s.Name, Hsn: s.HsnCode));

        // T31a/F7: the rate shown is the sales profile's version valid today (resolver, document country), batched. With no country, profile or version it is 0 with a warning (the mirror tax is no longer read).
        var percents = await CurrentPercentsAsync(productIds, ct);

        // TP-4: the price basis the unit prices are in (product, else company: the rule of the preview and the save) and the effective HSN/SAC (product, else subcategory).
        var companyId = db.CompanyContext.RequireCompanyId();
        var settings = await db.BusinessSettings.AsNoTracking().Where(s => s.CompanyId == companyId).SingleAsync(ct);

        // R3a: the FIFO layers at the selling location (draw order) and every active unit of the product (an MRP can come from a larger unit).
        var layersByProduct = new Dictionary<Guid, List<(decimal Qty, decimal? Mrp, decimal? Factor)>>();
        if (locationId is { } layerLocation)
        {
            var layerRows = await (
                from balance in db.BatchLocationBalances.AsNoTracking()
                join batch in db.PurchaseBatches.AsNoTracking() on balance.PurchaseBatchId equals batch.Id
                where balance.StockLocationId == layerLocation && productIds.Contains(balance.ProductId) && balance.RemainingBaseQty > 0
                orderby batch.CreatedAt, batch.BatchSequence
                select new { balance.ProductId, balance.RemainingBaseQty, batch.Mrp, batch.MrpUnitFactor }).ToListAsync(ct);
            foreach (var row in layerRows)
            {
                if (!layersByProduct.TryGetValue(row.ProductId, out var list)) layersByProduct[row.ProductId] = list = [];
                list.Add((row.RemainingBaseQty, row.Mrp, row.MrpUnitFactor));
            }
        }
        var activeUnitsByProduct = (await db.ProductUnits.AsNoTracking().Where(u => productIds.Contains(u.ProductId) && u.IsActive).ToListAsync(ct))
            .GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => g.ToList());

        SaleCatalogUnitDto ToUnitDto(Product p, ProductUnit u)
        {
            var rows = openPrices.GetValueOrDefault(u.Id) ?? [];
            var resolved = PriceResolver.Resolve(rows, priceLevel, priceBranch);
            var current = resolved?.Price;
            var levelPrices = Enum.GetValues<PriceLevel>().Select(lv =>
            {
                var r = PriceResolver.Resolve(rows, lv, priceBranch);
                return new SaleLevelPriceDto(lv, r?.Price, r?.LevelUsed, r?.Scope);
            }).ToList();
            var all = activeUnitsByProduct.GetValueOrDefault(p.Id) ?? [];
            var layers = new List<SaleMrpLayerDto>();
            foreach (var (qty, batchMrp, factor) in layersByProduct.GetValueOrDefault(p.Id) ?? [])
            {
                var mrp = MrpResolver.Resolve(u, all, batchMrp, factor);
                var shown = mrp is { } value && value.Snapshot > 0 ? value.Snapshot : (decimal?)null;
                if (layers.Count > 0 && layers[^1].Mrp == shown) layers[^1] = layers[^1] with { BaseQty = layers[^1].BaseQty + qty };
                else layers.Add(new SaleMrpLayerDto(qty, shown));
            }
            var master = MrpResolver.Resolve(u, all, null, null);
            var firstMrp = layers.Count > 0 ? layers[0].Mrp : master is { } m && m.Snapshot > 0 ? m.Snapshot : (decimal?)null;
            return new SaleCatalogUnitDto(
                u.Id, u.UnitId, u.Unit.ShortCode, u.Label ?? u.Unit.Name,
                u.ConversionFactorToBase, u.Unit.DecimalPlaces, u.IsBaseUnit, u.IsDefaultSalesUnit,
                current, u.Barcode, firstMrp, current ?? firstMrp, layers,
                resolved?.LevelUsed, resolved?.Scope, levelPrices);
        }

        return products.Select(p => new SaleCatalogProductDto(
            p.Id, p.Sku, p.Name, p.Category, p.BaseUnit.ShortCode,
            qtyByProduct.GetValueOrDefault(p.Id, 0m), percents.GetValueOrDefault(p.Id, 0m),
            p.Units.OrderBy(u => u.SortOrder).Select(u => ToUnitDto(p, u)).ToList(),
            locationId,
            p.CategoryId, p.SubcategoryId is { } sid && subs.TryGetValue(sid, out var sub) ? sub.Name : null,
            SalesTaxRules.PriceIncludesTax(p, settings),
            !string.IsNullOrEmpty(p.HsnCode) ? p.HsnCode : p.SubcategoryId is { } hid && subs.TryGetValue(hid, out var hsnSub) ? hsnSub.Hsn : null,
            percents.ContainsKey(p.Id) ? null : "No tax rate applies to this product today: it shows 0%. Assign a tax profile with a valid version.",
            settings.BlockSalesAboveMrp
        )).ToList();
    }

    private async Task<IReadOnlyDictionary<Guid, decimal>> CurrentPercentsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        try
        {
            var countryId = await resolver.ResolveDocumentCountryAsync(db.BranchContext.ActiveBranchId, "branchId", ct);
            return await resolver.ResolveCurrentSalesPercentsAsync(countryId, await TaxDates.TodayAsync(db, countryId, clock, ct), productIds, ct);
        }
        catch (DomainValidationException)
        {
            return new Dictionary<Guid, decimal>(); // no country configured: the mirror rate, as before
        }
    }

    /// <summary>Selling location for catalog availability: the requested one (must be visible by branch access, else 403 branch_access_denied),
    /// otherwise the active BranchStore of the working branch (requested/primary/default). Null when none exists.</summary>
    private async Task<(Guid? LocationId, ObjectResult? Denied)> ResolveCatalogLocationAsync(Guid? requested, CancellationToken ct)
    {
        if (requested is not null)
        {
            // Only a location the caller could sell from (same rules as POST /sales: own branch store or vehicle, a central vehicle
            // with Sales.Create company-wide; active, CanSell). Anything else is one 403, so the catalog never reveals other stock.
            try
            {
                return (await salesService.ResolveSellingLocationAsync(requested, ct), null);
            }
            catch (DomainValidationException)
            {
                return (null, Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "You do not have access to this stock location.",
                    extensions: new Dictionary<string, object?> { ["code"] = CompanyContextMiddleware.BranchAccessDeniedCode }));
            }
        }

        var companyId = db.CompanyContext.RequireCompanyId();
        // ActiveBranchId is resolved by the middleware (header, primary, company default); the lookup only covers contexts built without it.
        var working = db.BranchContext.ActiveBranchId
            ?? await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId && b.IsDefault).Select(b => (Guid?)b.Id).FirstOrDefaultAsync(ct);
        if (working is not { } branchId) return (null, null);

        var store = await db.StockLocations.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.BranchId == branchId && l.LocationType == StockLocationType.BranchStore && l.IsActive)
            .Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        return (store, null);
    }

    [HttpGet]
    [Authorize(Policy = "Sales.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<PagedResult<SalesInvoiceListItemDto>>> List(
        [FromQuery] string? search, [FromQuery] Guid? customerId, [FromQuery] PaymentStatus? paymentStatus, [FromQuery] SalesStatus? status,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] Guid? branchId = null, [FromQuery] Guid? stockLocationId = null, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;

        if (stockLocationId is not null
            && (await StockVisibility.LoadAsync(db, effectivePermissions, "Sales.View", ct)).DenyUnlessVisible(this, stockLocationId) is { } locationDenied) return locationDenied;

        var query = db.SalesInvoices.Include(i => i.Customer).AsQueryable();
        if (branchId is not null) query = query.Where(i => i.BranchId == branchId);
        if (stockLocationId is not null) query = query.Where(i => i.StockLocationId == stockLocationId);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            query = query.Where(i => i.InvoiceNo.ToLower().Contains(s) || i.Customer.Name.ToLower().Contains(s));
        }
        if (customerId is not null) query = query.Where(i => i.CustomerId == customerId);
        if (status is not null) query = query.Where(i => i.Status == status);
        if (dateFrom is not null) query = query.Where(i => i.InvoiceDate >= dateFrom);
        if (dateTo is not null) query = query.Where(i => i.InvoiceDate <= dateTo);
        if (paymentStatus is not null)
        {
            query = paymentStatus switch
            {
                PaymentStatus.Due => query.Where(i => i.PaidAmount <= 0 && i.GrandTotal - i.ReturnedAmount > 0),
                PaymentStatus.Paid => query.Where(i => i.GrandTotal - i.ReturnedAmount <= 0 || i.PaidAmount >= i.GrandTotal - i.ReturnedAmount),
                _ => query.Where(i => i.PaidAmount > 0 && i.PaidAmount < i.GrandTotal - i.ReturnedAmount),
            };
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.InvoiceNo)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new SalesInvoiceListItemDto(
                i.Id, i.InvoiceNo, i.Customer.Name, i.InvoiceDate, i.GrandTotal, i.PaidAmount,
                i.Status == SalesStatus.Cancelled || i.GrandTotal - i.ReturnedAmount - i.PaidAmount < 0 ? 0 : i.GrandTotal - i.ReturnedAmount - i.PaidAmount,
                i.GrandTotal - i.ReturnedAmount <= 0 || i.PaidAmount >= i.GrandTotal - i.ReturnedAmount ? PaymentStatus.Paid
                    : i.PaidAmount <= 0 ? PaymentStatus.Due : PaymentStatus.PartiallyPaid,
                i.Status, i.BranchId, null, null, i.StockLocationId))
            .ToListAsync(ct);

        var labels = await BranchLabels.LoadAsync(db, ct);
        items = items.Select(i => i with { BranchCode = labels.Code(i.BranchId), BranchName = labels.Name(i.BranchId) }).ToList();
        var locLabels = await StockLocationLabels.LoadAsync(db, ct);
        items = items.Select(i => i with { StockLocationCode = locLabels.Code(i.StockLocationId!.Value), StockLocationName = locLabels.Name(i.StockLocationId!.Value) }).ToList();

        return Ok(new PagedResult<SalesInvoiceListItemDto>(items, total, page, pageSize));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "Sales.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<SalesInvoiceDetailDto>> Get(Guid id, CancellationToken ct)
    {
        var invoice = await db.SalesInvoices
            .Include(i => i.Customer)
            .Include(i => i.CreatedByUser)
            .Include(i => i.Lines).ThenInclude(l => l.Product).ThenInclude(pr => pr.BaseUnit)
            .Include(i => i.Lines).ThenInclude(l => l.ProductUnit).ThenInclude(u => u.Unit)
            .Include(i => i.Lines).ThenInclude(l => l.Product).ThenInclude(pr => pr.Units).ThenInclude(u => u.Unit)
            .Include(i => i.Lines).ThenInclude(l => l.BatchConsumptions).ThenInclude(c => c.PurchaseBatch)
            .Include(i => i.Lines).ThenInclude(l => l.Taxes)
            .Include(i => i.Payments).ThenInclude(pay => pay.CreatedByUser)
            .Include(i => i.Payments).ThenInclude(pay => pay.SalesReturn)
            .Include(i => i.Returns).ThenInclude(r => r.Lines)
            .AsSplitQuery()
            .SingleOrDefaultAsync(i => i.Id == id, ct);

        if (invoice is null) return NotFound();

        // Seller GSTIN = the branch's own GSTIN, else the company's (current value; a snapshot on the invoice is Phase 10).
        var labels = await BranchLabels.LoadAsync(db, ct);
        var locLabels = await StockLocationLabels.LoadAsync(db, ct);
        var branchGstin = await db.Branches.AsNoTracking()
            .Where(b => b.CompanyId == invoice.CompanyId && b.Id == invoice.BranchId).Select(b => b.Gstin).SingleOrDefaultAsync(ct);
        var sellerGstin = branchGstin ?? await db.GetCompanyGstinAsync(ct);
        // Batch source labels: documented "Branch"-filter bypass (D7). A batch bought or adjusted at another branch must still be
        // labelled for a branch-restricted user (the reference number is company-internal traceability); the label is looked up
        // by batch id instead of Include-ing PurchaseOrder/StockAdjustment, which the filter would null out.
        var batchIds = invoice.Lines.SelectMany(l => l.BatchConsumptions).Select(c => c.PurchaseBatchId).Distinct().ToList();
        var batchSources = (await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(b => batchIds.Contains(b.Id))
            .Select(b => new
            {
                b.Id,
                IsPurchase = b.PurchaseOrderLineId != null,
                RefNo = b.PurchaseOrderLineId != null ? b.PurchaseOrderLine!.PurchaseOrder.PurchaseNo : b.StockAdjustment!.AdjustmentNo,
                PurchaseOrderId = b.PurchaseOrderLineId != null ? b.PurchaseOrderLine!.PurchaseOrderId : (Guid?)null,
            })
            .ToListAsync(ct))
            .ToDictionary(b => b.Id, b => new BatchSource(b.IsPurchase ? "Purchase" : "Adjustment", b.RefNo, b.PurchaseOrderId));

        // TP-4: names of the snapshotted profiles and states (the rows only carry ids).
        var profileIds = invoice.Lines.Where(l => l.TaxProfileId != null).Select(l => l.TaxProfileId!.Value).Distinct().ToList();
        var profileNames = await db.TaxProfiles.AsNoTracking().Where(t => profileIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        // T31b: the seller block, from the invoice's branch with the company settings as fallback (read here, not through the Masters endpoints, so any reader of the invoice gets it).
        var branch = await db.Branches.AsNoTracking().Where(b => b.CompanyId == invoice.CompanyId && b.Id == invoice.BranchId)
            .Select(b => new { b.AddressLine, b.City, b.State, b.StateId }).SingleOrDefaultAsync(ct);
        var company = await db.BusinessSettings.AsNoTracking().Where(b => b.CompanyId == invoice.CompanyId)
            .Select(b => new { b.BusinessName, b.AddressLine, b.City, b.State, b.StateId }).SingleAsync(ct);
        var sellerStateId = invoice.SellerStateId ?? branch?.StateId ?? company.StateId;
        var stateIds = new[] { invoice.PlaceOfSupplyStateId, sellerStateId }.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var states = await db.States.AsNoTracking().Where(st => stateIds.Contains(st.Id)).ToDictionaryAsync(st => st.Id, st => (st.Name, Code: st.GstStateCode), ct);
        var stateNames = states.ToDictionary(kv => kv.Key, kv => kv.Value.Name);
        var hasBranchAddress = !string.IsNullOrWhiteSpace(branch?.AddressLine) || !string.IsNullOrWhiteSpace(branch?.City);
        var sellerAddress = string.Join(", ", (hasBranchAddress ? new[] { branch!.AddressLine, branch.City } : [company.AddressLine, company.City]).Where(x => !string.IsNullOrWhiteSpace(x)));

        // Payment gateway: the provider's payment id of every gateway-booked entry (the entry only holds the link).
        var gatewayIds = invoice.Payments.Where(p => p.GatewayPaymentId != null).Select(p => p.GatewayPaymentId!.Value).Distinct().ToList();
        var providerIds = gatewayIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.GatewayPayments.AsNoTracking().Where(g => gatewayIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.ProviderPaymentId, ct);

        var detail = ToDetail(invoice, batchSources, profileNames);
        return Ok(detail with
        {
            Payments = detail.Payments.Select(p => p.GatewayPaymentId is { } gid ? p with { ProviderPaymentId = providerIds.GetValueOrDefault(gid) } : p).ToList(),
            PlaceOfSupplyStateName = invoice.PlaceOfSupplyStateId is { } ps ? stateNames.GetValueOrDefault(ps) : null,
            SellerStateName = sellerStateId is { } ss ? stateNames.GetValueOrDefault(ss) ?? (!string.IsNullOrWhiteSpace(branch?.State) ? branch!.State : company.State) : null,
            SellerStateGstCode = sellerStateId is { } sc && states.TryGetValue(sc, out var sellerState) ? sellerState.Code : null,
            PlaceOfSupplyStateGstCode = invoice.PlaceOfSupplyStateId is { } pc && states.TryGetValue(pc, out var posState) ? posState.Code : null,
            SellerName = company.BusinessName,
            SellerAddress = sellerAddress.Length == 0 ? null : sellerAddress,
            SellerTaxIdLabel = invoice.PlaceOfSupply == PlaceOfSupply.NotApplicable ? "TRN" : "GSTIN",
            Warnings = invoice.Warnings.Select(w => new SalesWarningDto(w.Field, w.Message)).ToList(),
            BranchCode = labels.Code(invoice.BranchId), BranchName = labels.Name(invoice.BranchId), StockLocationId = invoice.StockLocationId, StockLocationCode = locLabels.Code(invoice.StockLocationId), StockLocationName = locLabels.Name(invoice.StockLocationId), SellerGstin = sellerGstin,
        });
    }

    private ActionResult BadPriceLevel()
    {
        ModelState.AddModelError("priceLevel", "Select a valid price level.");
        return ValidationProblem(ModelState);
    }

    [HttpPost]
    [Authorize(Policy = "Sales.Create")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> Create(CreateSaleRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (request.PriceLevel is { } requested && !Enum.IsDefined(requested)) return BadPriceLevel();
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);

        // BR19a: a whole-bill discount needs Sales.BillDiscount at the working branch (the service checks it again).
        if ((request.BillDiscountPercent is > 0 || request.BillDiscountAmount is > 0) && !await HasPermissionAsync("Sales.BillDiscount", ct))
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "You are not allowed to give a whole-bill discount.");
        }

        var input = new CreateSaleInput(
            request.CustomerId!.Value, request.InvoiceDate, request.PaymentMethod, request.PaidAmount,
            request.Lines.Select(l => new SaleLineInput(l.ProductId!.Value, l.ProductUnitId!.Value, l.Qty, l.UnitPrice, l.Discount, l.OverridePrice, l.AboveMrpReason)).ToList(),
            request.AccountId, key, await HasPermissionAsync("Sales.PriceOverride", ct), request.StockLocationId,
            request.BillDiscountPercent, request.BillDiscountAmount, request.BillCharges, request.ExpectedGrandTotal, request.Utr,
            request.Reference, request.CardLast4, request.CardNetwork, request.ReceivedOn, request.PriceLevel);

        try
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
            var invoice = await salesService.CreateSaleAsync(input, userId, ct);
            return await Get(invoice.Id, ct); // the same tracked instance, so the (unstored) warnings of this save are on it
        }
        catch (DomainValidationException ex)
        {
            // Every field error, not only the first, so the POS can mark all rows at once.
            foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>A permission evaluated server-side at the working branch (Phase 7), or held company-wide; token claims are not used.</summary>
    private async Task<bool> HasPermissionAsync(string code, CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var branchContext = HttpContext.RequestServices.GetRequiredService<BranchContext>();
        var working = branchContext.ActiveBranchId;
        if (set.HasCompanyLevel(code)) return true;
        return working is { } id && set.HasAtBranch(code, id);
    }

    [HttpPost("{id:guid}/payments")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> AddPayment(Guid id, AddSalePaymentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        try
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
            var invoice = await salesService.AddPaymentAsync(
                id, new AddSalePaymentInput(request.Amount, request.PaymentMethod, request.ExpectedDue, request.AccountId, request.Utr,
                    request.Reference, request.CardLast4, request.CardNetwork, request.ReceivedOn), userId, ct);
            if (invoice is null) return NotFound();

            return await Get(id, ct);
        }
        catch (DomainValidationException ex) when (ex.Field == "Status")
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpPost("{id:guid}/refunds")]
    [Authorize(Policy = "Sales.Refund")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> AddRefund(Guid id, AddSaleRefundRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        try
        {
            var invoice = await salesService.AddRefundAsync(
                id, new AddSaleRefundInput(request.Amount, request.PaymentMethod, request.ExpectedRefundable, request.AccountId, request.Reason, request.SalesReturnId, request.Reference),
                CurrentUserId(), ct);
            if (invoice is null) return NotFound();

            return await Get(id, ct);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpPost("{id:guid}/payments/{paymentId:guid}/reverse")]
    [Authorize(Policy = "Sales.Refund")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> ReversePayment(Guid id, Guid paymentId, ReversePaymentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        try
        {
            var invoice = await salesService.ReversePaymentAsync(id, paymentId, new ReversePaymentInput(request.Reason) { AiAssistedFields = request.AiAssistedFields.ToDomain() }, CurrentUserId(), ct);
            if (invoice is null) return NotFound();

            return await Get(id, ct);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = "Sales.Cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        try
        {
            await salesService.CancelSaleAsync(id, CurrentUserId(), ct);
            return NoContent();
        }
        catch (DomainValidationException ex)
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);

    private sealed record BatchSource(string SourceType, string RefNo, Guid? PurchaseOrderId);

    private static SalesInvoiceDetailDto ToDetail(SalesInvoice i, IReadOnlyDictionary<Guid, BatchSource> batchSources, Dictionary<Guid, string> profileNames)
    {
        var returnedByLine = i.Returns.SelectMany(r => r.Lines).GroupBy(l => l.SalesInvoiceLineId).ToDictionary(g => g.Key, g => g.Sum(l => l.BaseQty));
        var reversed = i.Payments.Where(p => p.ReversesPaymentId != null).Select(p => p.ReversesPaymentId!.Value).ToHashSet();
        return ToDetail(i, returnedByLine, reversed, batchSources, profileNames);
    }

    /// <summary>The tax rows of a sales or return line. <c>IsLegacy</c>: no component and no treatment (written before the calculator).</summary>
    internal static List<SalesLineTaxDto> ToTaxDtos(IEnumerable<LineTaxBase> rows) => rows
        .OrderBy(t => t.TaxComponentId == null ? 1 : 0).ThenBy(t => t.Kind).ThenBy(t => t.ComponentCode, StringComparer.Ordinal)
        .Select(t => new SalesLineTaxDto(
            t.TaxComponentId, t.ComponentCode, t.Kind, t.Method, t.RatePercent, t.AmountPerBaseUnit, t.BaseAmount, t.TaxAmount, t.Treatment,
            t.TaxComponentId == null && t.Treatment == null)).ToList();

    private static SalesInvoiceDetailDto ToDetail(
        SalesInvoice i, Dictionary<Guid, decimal> returnedByLine, HashSet<Guid> reversed, IReadOnlyDictionary<Guid, BatchSource> batchSources,
        Dictionary<Guid, string> profileNames) => new(
        i.Id, i.InvoiceNo, i.CustomerId, i.Customer.Name, i.InvoiceDate,
        i.PaymentMethod, i.PaidAmount, i.DueAmount, i.PaymentStatus,
        i.Subtotal, i.TaxTotal, i.DiscountTotal, i.GrandTotal,
        i.Status, $"{i.CreatedByUser.FirstName} {i.CreatedByUser.LastName}", i.CreatedAt, i.CancelledAt,
        i.Lines.Select(l => new SalesInvoiceLineDto(
            l.Id, l.ProductId, l.Product.Name, l.ProductUnitId, l.ProductUnit.Label ?? l.ProductUnit.Unit.Name, l.UnitCode,
            l.ConversionFactorToBase, l.ProductUnit.Unit.DecimalPlaces,
            l.Qty, l.BaseQty, l.Product.BaseUnit.ShortCode, l.Product.BaseUnit.DecimalPlaces,
            l.UnitPrice, l.ListUnitPrice, l.PriceOverridden,
            l.TaxRatePercent, l.Discount, l.TaxableValue, l.TaxAmount, l.LineTotal, l.CostOfGoodsSold,
            returnedByLine.GetValueOrDefault(l.Id), ReturnableBase(i, l, returnedByLine), ReturnUnits(i, l, returnedByLine),
            l.BatchConsumptions.OrderBy(c => c.PurchaseBatch.BatchSequence).Select(c => new SaleBatchConsumptionDto(
                c.PurchaseBatchId, PurchaseBatch.FormatInternalBatchNo(c.PurchaseBatch.BatchSequence), c.PurchaseBatch.SupplierBatchNumber,
                batchSources[c.PurchaseBatchId].SourceType,
                batchSources[c.PurchaseBatchId].RefNo,
                batchSources[c.PurchaseBatchId].PurchaseOrderId,
                c.QtyBaseUnits, c.ReturnedQtyBaseUnits, c.UnitCost)).ToList(),
            ToTaxDtos(l.Taxes), l.TaxProfileId, l.TaxProfileId is { } pid ? profileNames.GetValueOrDefault(pid) : null, l.TaxProfileVersionId,
            l.PlaceOfSupply, l.PriceIncludesTax, l.HsnCode, l.BillDiscountShare, l.BillChargeShare,
            l.Mrp, l.MrpCheckUnitPrice, l.AboveMrp, l.AboveMrpReason, l.PriceSource, l.PriceLevel, l.PriceScope,
            l.OfferId is { } offerId ? new SaleOfferDto(offerId, l.OfferName!, l.OfferKind!.Value, l.OfferValue!.Value, l.OfferDiscount) : null, l.BillOfferShare
        )).ToList(),
        i.Payments.OrderBy(pay => pay.CreatedAt).Select(pay => ToPaymentDto(pay, reversed)).ToList(),
        i.ReturnedAmount, i.NetTotal, i.RefundableAmount,
        i.Returns.OrderBy(r => r.CreatedAt).Select(r => new SalesReturnSummaryDto(
            r.Id, r.ReturnNo, r.ReturnDate, r.Total,
            i.Payments.Where(p => p.SalesReturnId == r.Id && p.Kind == PaymentEntryKind.Refund).Sum(p => p.Amount)
        )).ToList(),
        i.BranchId, null, null, null,
        TaxableTotal: i.TaxableTotal ?? i.Subtotal - i.DiscountTotal, // NULL on history
        BillDiscountPercent: i.BillDiscountPercent, BillDiscountAmount: i.BillDiscountAmount, BillCharges: i.BillCharges,
        PlaceOfSupply: i.PlaceOfSupply,
        Regime: i.PlaceOfSupply is { } place ? place == PlaceOfSupply.NotApplicable ? TaxRegime.Vat : TaxRegime.Gst : null,
        PlaceOfSupplyStateId: i.PlaceOfSupplyStateId, SellerStateId: i.SellerStateId, PartyTaxStatus: i.PartyTaxStatus, PriceLevel: i.PriceLevel,
        BillOffer: i.BillOfferId is { } billOfferId ? new SaleOfferDto(billOfferId, i.BillOfferName!, i.BillOfferKind!.Value, i.BillOfferValue!.Value, i.BillOfferAmount) : null,
        BillOfferMinAmount: i.BillOfferMinAmount);

    private static decimal ReturnableBase(SalesInvoice i, SalesInvoiceLine l, Dictionary<Guid, decimal> returnedByLine) =>
        i.Status == SalesStatus.Cancelled ? 0 : Math.Max(0, l.BaseQty - returnedByLine.GetValueOrDefault(l.Id));

    // The line's own unit (even if deactivated since) plus every active unit of the product.
    private static List<SaleReturnUnitDto> ReturnUnits(SalesInvoice i, SalesInvoiceLine l, Dictionary<Guid, decimal> returnedByLine)
    {
        var returnable = ReturnableBase(i, l, returnedByLine);
        return returnable <= 0
            ? []
            : l.Product.Units.Where(u => u.IsActive || u.Id == l.ProductUnitId).OrderBy(u => u.SortOrder)
                .Select(u => new SaleReturnUnitDto(
                    u.Id, u.Unit.ShortCode, u.Label ?? u.Unit.Name, u.Unit.DecimalPlaces, u.ConversionFactorToBase, u.Id == l.ProductUnitId,
                    StockQuantity.MaxEnterableQty(returnable, u.ConversionFactorToBase, u.Unit.DecimalPlaces, l.Product.BaseUnit.DecimalPlaces)))
                .ToList();
    }

    internal static SalesPaymentDto ToPaymentDto(SalesPayment pay, HashSet<Guid> reversed) => new(
        pay.Id, pay.Kind, pay.PaymentDate, pay.Amount, pay.PaymentMethod,
        $"{pay.CreatedByUser.FirstName} {pay.CreatedByUser.LastName}", pay.CreatedAt,
        reversed.Contains(pay.Id), pay.Reason, pay.SalesReturn?.ReturnNo, pay.Reference, pay.Provider, pay.UpiVpa, pay.UpiPayeeName,
        pay.CardLast4, pay.CardNetwork, pay.ReceivedOn, pay.GatewayPaymentId);
}

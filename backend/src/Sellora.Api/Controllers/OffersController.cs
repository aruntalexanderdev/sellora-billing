using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Offers;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>R5a offers: definition and lifecycle. Who may do what to which offer is decided by <see cref="IOfferService"/>; the policies only open the endpoints.</summary>
[ApiController]
[Route("api/v1/offers")]
[Authorize(Policy = "Offers.View")]
public class OffersController(SelloraDbContext db, IOfferService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OfferListDto>> List(
        [FromQuery] OfferDisplayStatus? status = null, [FromQuery] Guid? branchId = null, [FromQuery] OfferKind? kind = null, [FromQuery] string? search = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var result = await service.ListAsync(new OfferQuery(status, branchId, kind, search, page, pageSize), ct);
        return Ok(new OfferListDto(await ToItemsAsync(result.Items, ct), result.Total, page, pageSize, result.Counts.ToDictionary(c => c.Key.ToString(), c => c.Value)));
    }

    [HttpGet("{id:guid}")]
    public Task<ActionResult<OfferDetailDto>> Get(Guid id, CancellationToken ct) => RunAsync(() => service.GetAsync(id, ct), ct);

    private const int PickerPageSize = 30;

    /// <summary>
    /// The item picker of the offer editor (R5a-D12): one search over categories, subcategories, product names, SKUs and barcodes. Without a search: the categories, or with <paramref name="categoryId"/> its
    /// subcategories and products. Its own endpoint because a branch user may manage offers without any inventory permission; it returns names only, no prices, cost or stock.
    /// </summary>
    [HttpGet("items")]
    [Authorize(Policy = "Offers.Manage")]
    public async Task<ActionResult<OfferPickerDto>> Items(
        [FromQuery] string? search = null, [FromQuery] Guid? categoryId = null, [FromQuery] bool byUnit = false, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        var term = search?.Trim().ToLower() ?? "";
        var categories = new List<OfferPickerCategoryDto>();
        if (page == 1)
        {
            if (categoryId is null)
            {
                categories.AddRange(await db.ProductCategories.AsNoTracking().Where(c => c.IsActive && (term == "" || c.Name.ToLower().Contains(term)))
                    .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).Take(term == "" ? 500 : 10)
                    .Select(c => new OfferPickerCategoryDto(OfferTargetType.Category, c.Id, c.Name, db.Products.Count(p => p.IsActive && p.CategoryId == c.Id))).ToListAsync(ct));
            }
            if (categoryId is not null || term != "")
            {
                categories.AddRange(await db.ProductSubcategories.AsNoTracking()
                    .Where(s => s.IsActive && s.Category.IsActive && (categoryId == null || s.CategoryId == categoryId) && (term == "" || s.Name.ToLower().Contains(term)))
                    .OrderBy(s => s.Category.Name).ThenBy(s => s.SortOrder).ThenBy(s => s.Name).Take(term == "" ? 500 : 10)
                    .Select(s => new OfferPickerCategoryDto(OfferTargetType.Subcategory, s.Id, s.Category.Name + " › " + s.Name, db.Products.Count(p => p.IsActive && p.SubcategoryId == s.Id))).ToListAsync(ct));
            }
        }
        if (categoryId is null && term == "") return Ok(new OfferPickerDto(categories, [], false, false));

        // A flat amount belongs to a unit that is sold (BR3); a percent covers the whole product, shown once with its base unit's barcode.
        var units = db.ProductUnits.AsNoTracking().Where(u => u.IsActive && u.Product.IsActive && (byUnit ? u.IsSellable : u.IsBaseUnit));
        var exact = term != "" && await db.ProductUnits.AsNoTracking().AnyAsync(u => u.IsActive && u.Product.IsActive && u.Barcode != null && u.Barcode.ToLower() == term, ct);
        if (exact)
        {
            units = byUnit
                ? units.Where(u => u.Barcode != null && u.Barcode.ToLower() == term)
                : units.Where(u => db.ProductUnits.Any(x => x.ProductId == u.ProductId && x.IsActive && x.Barcode != null && x.Barcode.ToLower() == term));
        }
        else
        {
            if (categoryId is { } category) units = units.Where(u => u.Product.CategoryId == category);
            if (term != "") units = units.Where(u => u.Product.Name.ToLower().Contains(term) || u.Product.Sku.ToLower().Contains(term));
        }
        var rows = await units.OrderBy(u => u.Product.Name).ThenBy(u => u.ProductId).ThenBy(u => u.SortOrder).ThenBy(u => u.Id)
            .Skip((page - 1) * PickerPageSize).Take(PickerPageSize + 1)
            .Select(u => new OfferPickerProductDto(u.ProductId, byUnit ? u.Id : null, u.Product.Name, byUnit ? u.Label ?? u.Unit.Name : null, u.Product.Sku,
                db.ProductCategories.Where(c => c.Id == u.Product.CategoryId).Select(c => c.Name).FirstOrDefault(), u.Barcode)).ToListAsync(ct);
        return Ok(new OfferPickerDto(exact ? [] : categories, rows.Take(PickerPageSize).ToList(), rows.Count > PickerPageSize, exact && rows.Count > 0));
    }

    [HttpPost]
    [Authorize(Policy = "Offers.Manage")]
    public async Task<ActionResult<OfferDetailDto>> Create(SaveOfferRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var result = await RunAsync(async () => await service.CreateAsync(ToInput(request), CurrentUserId(), ct), ct);
        return result.Result is OkObjectResult { Value: OfferDetailDto dto } ? CreatedAtAction(nameof(Get), new { id = dto.Offer.Id }, dto) : result;
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Offers.Manage")]
    public async Task<ActionResult<OfferDetailDto>> Update(Guid id, SaveOfferRequest request, CancellationToken ct)
    {
        if (request.Version is null) ModelState.AddModelError("version", "The version of the offer is required.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        return await RunAsync(() => service.UpdateAsync(id, ToInput(request), request.Version!.Value, CurrentUserId(), ct), ct);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "Offers.Manage")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        try
        {
            return await service.DeleteAsync(id, CurrentUserId(), ct) ? NoContent() : NotFound();
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
        catch (OfferForbiddenException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }

    [HttpPost("{id:guid}/submit")]
    [Authorize(Policy = "Offers.Manage")]
    public Task<ActionResult<OfferDetailDto>> Submit(Guid id, OfferVersionRequest request, CancellationToken ct) =>
        RunAsync(() => service.SubmitAsync(id, request.Version!.Value, CurrentUserId(), ct), ct);

    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = "Offers.Approve")]
    public Task<ActionResult<OfferDetailDto>> Approve(Guid id, OfferVersionRequest request, CancellationToken ct) =>
        RunAsync(() => service.ApproveAsync(id, request.Version!.Value, CurrentUserId(), ct), ct);

    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = "Offers.Approve")]
    public Task<ActionResult<OfferDetailDto>> Reject(Guid id, RejectOfferRequest request, CancellationToken ct) =>
        RunAsync(() => service.RejectAsync(id, request.Version!.Value, request.Reason, CurrentUserId(), ct), ct);

    [HttpPost("{id:guid}/pause")]
    [Authorize(Policy = "Offers.Manage")]
    public Task<ActionResult<OfferDetailDto>> Pause(Guid id, OfferVersionRequest request, CancellationToken ct) =>
        RunAsync(() => service.PauseAsync(id, request.Version!.Value, CurrentUserId(), ct), ct);

    [HttpPost("{id:guid}/resume")]
    [Authorize(Policy = "Offers.Manage")]
    public Task<ActionResult<OfferDetailDto>> Resume(Guid id, OfferVersionRequest request, CancellationToken ct) =>
        RunAsync(() => service.ResumeAsync(id, request.Version!.Value, CurrentUserId(), ct), ct);

    [HttpPost("{id:guid}/end")]
    [Authorize(Policy = "Offers.Manage")]
    public Task<ActionResult<OfferDetailDto>> End(Guid id, OfferVersionRequest request, CancellationToken ct) =>
        RunAsync(() => service.EndAsync(id, request.Version!.Value, CurrentUserId(), ct), ct);

    // A stale version (DbUpdateConcurrencyException) becomes a 409 in GlobalExceptionHandler.
    private async Task<ActionResult<OfferDetailDto>> RunAsync(Func<Task<OfferView?>> command, CancellationToken ct)
    {
        try
        {
            return await command() is { } view ? Ok(await ToDetailAsync(view, ct)) : NotFound();
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
        catch (OfferForbiddenException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }

    private ActionResult Invalid(DomainValidationException ex)
    {
        foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
        return ValidationProblem(ModelState);
    }

    private static OfferInput ToInput(SaveOfferRequest r) => new(
        r.Name!, r.Kind!.Value, r.Value, r.StartsAt!.Value, r.EndsAt!.Value,
        (r.Targets ?? []).Select(t => new OfferTargetInput(t.TargetType!.Value, t.ProductId, t.ProductUnitId, t.CategoryId, t.SubcategoryId)).ToList(),
        r.Description, r.MaxDiscount, r.MinBillAmount, r.Weekdays, r.WindowStart, r.WindowEnd, r.PriceLevels, r.AllBranches, r.BranchIds, r.AllowBelowCost);

    private async Task<OfferDetailDto> ToDetailAsync(OfferView view, CancellationToken ct)
    {
        var o = view.Offer;
        // The people and reasons behind a company offer are the company's; a branch user has no action on it and sees no history.
        var history = o.BranchId is null && view.Actions.Count == 0 && db.BranchContext.AllowedBranchIds is not null
            ? []
            : await (from e in db.AuditEvents.AsNoTracking()
                     join u in db.Users.AsNoTracking() on e.ActorUserId equals u.Id into users
                     from u in users.DefaultIfEmpty()
                     where e.TargetType == AuditTargets.Offer && e.TargetId == o.Id
                     orderby e.OccurredAt descending
                     select new OfferHistoryDto(e.OccurredAt, e.Action, u == null ? "" : (u.FirstName + " " + u.LastName).Trim(), e.Reason)).ToListAsync(ct);
        return new OfferDetailDto((await ToItemsAsync([view], ct))[0], o.Description, o.AllowBelowCost, o.PausedByCompany, o.RejectionReason, history);
    }

    private async Task<IReadOnlyList<OfferListItemDto>> ToItemsAsync(IReadOnlyList<OfferView> views, CancellationToken ct)
    {
        var offers = views.Select(v => v.Offer).ToList();
        var targets = offers.SelectMany(o => o.Targets).ToList();
        var productIds = targets.Where(t => t.ProductId != null).Select(t => t.ProductId!.Value).Distinct().ToList();
        var unitIds = targets.Where(t => t.ProductUnitId != null).Select(t => t.ProductUnitId!.Value).Distinct().ToList();
        var categoryIds = targets.Where(t => t.CategoryId != null).Select(t => t.CategoryId!.Value).Distinct().ToList();
        var subcategoryIds = targets.Where(t => t.SubcategoryId != null).Select(t => t.SubcategoryId!.Value).Distinct().ToList();
        var branchIds = offers.SelectMany(o => o.Branches.Select(b => b.BranchId).Concat(o.BranchId is { } b ? [b] : [])).Distinct().ToList();

        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var units = await db.ProductUnits.AsNoTracking().Where(u => unitIds.Contains(u.Id)).Select(u => new { u.Id, Name = u.Label ?? u.Unit.Name }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        var categories = await db.ProductCategories.AsNoTracking().Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var subcategories = await db.ProductSubcategories.AsNoTracking().Where(s => subcategoryIds.Contains(s.Id)).Select(s => new { s.Id, Name = s.Category.Name + " › " + s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var branches = await db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).Select(b => new OfferBranchDto(b.Id, b.Code, b.Name)).ToDictionaryAsync(b => b.Id, ct);

        var inCategory = await db.Products.AsNoTracking().Where(p => p.IsActive && p.CategoryId != null && categoryIds.Contains(p.CategoryId.Value))
            .GroupBy(p => p.CategoryId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var inSubcategory = await db.Products.AsNoTracking().Where(p => p.IsActive && p.SubcategoryId != null && subcategoryIds.Contains(p.SubcategoryId.Value))
            .GroupBy(p => p.SubcategoryId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        int? Covers(OfferTarget t) => t.CategoryId is { } c ? inCategory.GetValueOrDefault(c) : t.SubcategoryId is { } s ? inSubcategory.GetValueOrDefault(s) : null;

        string TargetName(OfferTarget t) => t.TargetType switch
        {
            OfferTargetType.Product => products.GetValueOrDefault(t.ProductId!.Value, ""),
            OfferTargetType.Category => categories.GetValueOrDefault(t.CategoryId!.Value, ""),
            _ => subcategories.GetValueOrDefault(t.SubcategoryId!.Value, ""),
        };

        return views.Select(v =>
        {
            var o = v.Offer;
            return new OfferListItemDto(
                o.Id, o.Name, o.Kind, o.Value, o.MaxDiscount, o.MinBillAmount, v.Status, o.BranchId is { } own ? branches.GetValueOrDefault(own) : null, o.AllBranches,
                o.Branches.Where(b => branches.ContainsKey(b.BranchId)).Select(b => branches[b.BranchId]).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                o.Targets.Select(t => new OfferTargetDto(t.TargetType, t.ProductId, t.ProductUnitId, t.CategoryId, t.SubcategoryId, TargetName(t), t.ProductUnitId is { } u ? units.GetValueOrDefault(u) : null, Covers(t)))
                    .OrderBy(t => t.TargetType).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                o.StartsAt, o.EndsAt, o.Weekdays, o.WindowStart, o.WindowEnd, o.PriceLevels.Select(l => l.PriceLevel).Order().ToList(), v.Actions, o.Version);
        }).ToList();
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}

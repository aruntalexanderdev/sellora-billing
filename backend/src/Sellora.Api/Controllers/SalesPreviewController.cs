using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>What a POS cart will cost when it is saved (R5a): same prices, batches, MRP split and tax as <c>POST /sales</c>. Read-only.
/// A whole-bill discount needs <c>Sales.BillDiscount</c> at the working branch (BR19a, 403).</summary>
[ApiController]
[Route("api/v1/sales")]
public class SalesPreviewController(ISalePreviewService service, IEffectivePermissionService effectivePermissions, BranchContext branchContext) : ControllerBase
{
    [HttpPost("preview")]
    [Authorize(Policy = "Sales.Create")]
    public async Task<ActionResult<SalePreviewDto>> Preview(SalePreviewRequest request, CancellationToken ct)
    {
        if (request.PriceLevel is { } level && !Enum.IsDefined(level)) ModelState.AddModelError("priceLevel", "Select a valid price level.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        if ((request.BillDiscountPercent is > 0 || request.BillDiscountAmount is > 0) && !await HasAsync("Sales.BillDiscount", ct))
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "You are not allowed to give a whole-bill discount.");
        }

        var input = new SalePreviewInput(
            request.CustomerId!.Value, request.InvoiceDate!.Value,
            request.Lines.Select(l => new SalePreviewLineInput(l.ProductId!.Value, l.ProductUnitId!.Value, l.Qty, l.UnitPrice, l.Discount)).ToList(),
            request.StockLocationId, request.PriceLevel, request.BillDiscountPercent, request.BillDiscountAmount, request.BillCharges);
        try
        {
            var preview = await service.PreviewAsync(input, ct);
            return Ok(new SalePreviewDto(
                TaxPreviewController.ToDto(preview.Tax),
                preview.Lines.Select(l => new SalePreviewLineDto(l.Qty, l.UnitPrice, l.Mrp, l.AboveMrp, l.StockShort, ToDto(l.Offer))).ToList(),
                ToDto(preview.BillOffer), preview.NextBillOffer is { } next ? new NextBillOfferDto(next.Name, next.MissingAmount) : null));
        }
        catch (DomainValidationException ex)
        {
            foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
            return ValidationProblem(ModelState);
        }
    }

    private static SaleOfferDto? ToDto(SalePreviewOffer? o) => o is null ? null : new SaleOfferDto(o.Id, o.Name, o.Kind, o.Value, o.Amount);

    // Same rule as the save (SalesController): company-wide, or at the working branch.
    private async Task<bool> HasAsync(string code, CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        return set.HasCompanyLevel(code) || (branchContext.ActiveBranchId is { } id && set.HasAtBranch(code, id));
    }
}

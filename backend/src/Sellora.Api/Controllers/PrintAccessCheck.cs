using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// PD-D43: whether the caller may print a consignment or a send-back. Reuses the visibility rules of the consignment and send-back read endpoints
/// (<see cref="ConsignmentAccess"/>, <see cref="SendBackReads"/>), so a document the API would 404 is a 404 here too, before any print log row.
/// </summary>
public sealed class PrintAccessCheck(SelloraDbContext db, IEffectivePermissionService permissions) : IPrintAccessCheck
{
    public Task<bool> CanViewAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default) => type switch
    {
        PrintDocumentType.Consignment => ConsignmentAccess.CanReadAsync(db, permissions, documentId, ct),
        PrintDocumentType.SendBack => SendBackReads.CanReadAsync(db, permissions, documentId, ct),
        PrintDocumentType.Shipment => ShipmentVisibleAsync(documentId, ct),
        _ => Task.FromResult(false),
    };

    /// <summary>Same rule as <c>ShipmentsController.Get</c>: the shipment's source location must be visible to the caller (FI-D32).</summary>
    private async Task<bool> ShipmentVisibleAsync(Guid id, CancellationToken ct)
    {
        var source = await db.Shipments.AsNoTracking().Where(s => s.Id == id).Select(s => (Guid?)s.SourceLocationId).FirstOrDefaultAsync(ct);
        return source is { } location && (await StockVisibility.LoadAsync(db, permissions, "Shipments.View", ct)).IsShipmentSourceVisible(location);
    }
}

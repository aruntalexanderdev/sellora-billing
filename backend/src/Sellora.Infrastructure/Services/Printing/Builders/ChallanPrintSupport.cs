using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Shared by the P3 builders (stock transfer, shipment, consignment, send-back, stock adjustment): dispatch batch costs, line and detail rows, and the Challan-layout document
/// assembly. Challan values are the dispatch FIFO batch cost in the base currency (PD-D45); when they are not shown the DTO carries no money at all, so a destination-only
/// reader never receives a cost. No quantity is ever summed across products.
/// </summary>
internal static class ChallanPrintSupport
{
    public const string DateFormat = "dd-MM-yyyy";

    /// <summary>The dispatch batch cost of one consignment line: Σ batch qty × batch unit cost, over Σ batch base qty.</summary>
    public readonly record struct DispatchCost(decimal Value, decimal BaseQty)
    {
        public decimal PerBaseUnit => BaseQty > 0 ? Value / BaseQty : 0m;
    }

    public static async Task<Dictionary<Guid, DispatchCost>> DispatchCostsAsync(SelloraDbContext db, IEnumerable<Guid> consignmentLineIds, CancellationToken ct)
    {
        var ids = consignmentLineIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.StockTransferLineBatches.AsNoTracking()
            .Where(b => b.ConsignmentLineId != null && ids.Contains(b.ConsignmentLineId.Value))
            .Select(b => new { LineId = b.ConsignmentLineId!.Value, b.DispatchedBaseQty, b.UnitCost }).ToListAsync(ct);
        return rows.GroupBy(r => r.LineId).ToDictionary(g => g.Key, g => new DispatchCost(g.Sum(r => r.DispatchedBaseQty * r.UnitCost), g.Sum(r => r.DispatchedBaseQty)));
    }

    /// <summary>Product name and HSN of a transfer line: the saved snapshot; a row not yet backfilled (no saved name) falls back to the live master (PD-D27, PD-D32).</summary>
    public static (string Name, string? Hsn) LineFacts(StockTransferLine? line, Guid productId, IReadOnlyDictionary<Guid, (string Name, string? Hsn)> live)
    {
        live.TryGetValue(productId, out var master);
        if (line?.ProductName is { } saved) return (saved, PrintBuilderCommon.Clean(line.HsnCode));
        return (master.Name ?? "Product", master.Hsn);
    }

    public static decimal Round(decimal value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero);

    /// <summary>One challan row. Value, rate and total are zero (and not shown) when <paramref name="showValue"/> is false.</summary>
    public static PrintLineDto Line(int sn, string name, string? hsn, decimal qty, string unitCode, decimal value, bool showValue, int decimals, string? group = null)
    {
        var shown = showValue ? Round(value, decimals) : 0m;
        var rate = showValue && qty > 0 ? Round(value / qty, decimals) : 0m;
        return new PrintLineDto(sn, name, hsn, qty, unitCode, rate, null, 0m, shown, 0m, 0m, shown) { Group = group };
    }

    /// <summary>Vehicle, driver and seal rows of the shipment's legs (own fleet by vehicle number, external by the typed number). Suffixed 1..n when there are several legs.</summary>
    public static async Task<List<PrintDetailDto>> LegDetailsAsync(SelloraDbContext db, IReadOnlyCollection<ShipmentVehicle> legs, CancellationToken ct)
    {
        var details = new List<PrintDetailDto>();
        if (legs.Count == 0) return details;
        var ownIds = legs.Where(l => l.VehicleId != null).Select(l => l.VehicleId!.Value).ToList();
        var numbers = ownIds.Count == 0 ? [] : await db.Vehicles.AsNoTracking().Where(v => ownIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VehicleNumber, ct);
        var suffix = legs.Count > 1;
        var n = 0;
        foreach (var leg in legs.OrderBy(l => l.Sequence))
        {
            n++;
            var tag = suffix ? $" {n}" : "";
            var number = leg.VehicleId is { } vid && numbers.TryGetValue(vid, out var own) ? own : PrintBuilderCommon.Clean(leg.ExternalVehicleNumber);
            if (number is not null) details.Add(new PrintDetailDto("Vehicle" + tag, number));
            var driver = string.Join(", ", new[] { PrintBuilderCommon.Clean(leg.DriverName), PrintBuilderCommon.Clean(leg.DriverPhone) }.Where(x => x is not null));
            if (driver.Length > 0) details.Add(new PrintDetailDto("Driver" + tag, driver));
            if (PrintBuilderCommon.Clean(leg.SealNumber) is { } seal) details.Add(new PrintDetailDto("Seal" + tag, seal));
        }
        return details;
    }

    /// <summary>Transporter (external provider) and transport reference of a shipment.</summary>
    public static IEnumerable<PrintDetailDto> TransportDetails(Shipment shipment)
    {
        if (PrintBuilderCommon.Clean(shipment.ProviderName) is { } provider)
        {
            yield return new PrintDetailDto("Transporter", PrintBuilderCommon.Clean(shipment.ProviderContact) is { } contact ? $"{provider}, {contact}" : provider);
        }
        if (PrintBuilderCommon.Clean(shipment.TransportReference) is { } reference) yield return new PrintDetailDto("Transport ref", reference);
    }

    public static async Task<Dictionary<Guid, StockLocation>> LocationsAsync(SelloraDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.StockLocations.AsNoTracking().Where(l => list.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
    }

    public static async Task<string> UserNameAsync(SelloraDbContext db, Guid userId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (u.FirstName + " " + u.LastName).Trim()).FirstOrDefaultAsync(ct) ?? "";

    /// <summary>The Challan-layout document: base currency, no tax block, value total (Net) only when values are shown, no amount in words, footer and signature as set.</summary>
    public static PrintDocumentDto Assemble(
        PrintDocumentType type, PrintBuildContext context, PrintSellerContext ctx, string title, bool cancelled, PrintPartyDto? party, PrintMetaDto meta,
        IReadOnlyList<PrintLineDto> lines, bool showValue, IReadOnlyList<string> copyLabels, bool showHsn)
    {
        var s = context.Settings;
        var net = showValue ? lines.Sum(l => l.LineTotal) : 0m;
        var totals = new PrintTotalsDto(net, 0m, 0m, 0m, null, net, 0m, 0m, null);
        return new PrintDocumentDto(PrintFormats.ToSlug(type), context.Format, title, copyLabels, context.CopyNo, context.CopyNo >= 2, cancelled,
            PrintBuilderCommon.BuildSeller(ctx, s), party, meta, lines, [], totals, PrintBuilderCommon.BuildCurrency(ctx, null, 1m), "", null, null,
            s.FooterText, null, PrintBuilderCommon.SignatureLabel(s), new PrintColumnsDto(showHsn, false, false, false) { Value = showValue })
        {
            Layout = PrintLayout.Challan,
        };
    }
}

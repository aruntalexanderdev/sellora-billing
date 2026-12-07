using Microsoft.EntityFrameworkCore;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;
using Sellora.Infrastructure.Services.Printing.Pdf;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Printing;

/// <summary>
/// P3 builders: stock transfer, shipment, consignment, send-back, stock adjustment, expense (AC35-AC40) on EF InMemory over the Phase 04/05 shipment fixtures:
/// 100 pc of the Pen at the Main store at cost 5 (a Box is 10 pc, so 1 Box = 50), Main store -> BLR store. Access is exercised through <see cref="PrintService"/>.
/// </summary>
public class PrintP3Tests
{
    private static readonly string[] AllCodes = [.. ShipmentWorld.Codes, "Inventory.View", "Expenses.View"];

    private static IEffectivePermissionService Everyone() => LocationWorld.Company(AllCodes);

    private static PrintService Service(SelloraDbContext db, IEffectivePermissionService permissions, IPrintAccessCheck? access = null) =>
        new(db, permissions, new PrintSettingsResolver(db),
        [
            new StockTransferPrintBuilder(db, permissions), new ShipmentPrintBuilder(db, permissions), new ConsignmentPrintBuilder(db, permissions),
            new SendBackPrintBuilder(db, permissions), new StockAdjustmentPrintBuilder(db), new ExpensePrintBuilder(db),
        ], new PrintPdfRenderer(), access ?? new PrintAccessCheck(db, permissions));

    private static PrintInput Preview(PrintFormat format = PrintFormat.A4, int? copies = null) => new(format, copies, true);
    private static PrintInput Logged(PrintFormat format = PrintFormat.A4, int? copies = null) => new(format, copies, false);

    private static async Task<PrintDocumentDto> PrintAsync(ShipmentWorld w, PrintDocumentType type, Guid id, IEffectivePermissionService? permissions = null,
        Guid? branch = null, IReadOnlySet<Guid>? allowed = null, PrintInput? input = null, int? copies = null)
    {
        await using var db = w.T.Db(branch, allowed);
        var doc = await Service(db, permissions ?? Everyone()).PrintAsync(type, id, input ?? Preview(copies: copies), w.UserId);
        Assert.NotNull(doc);
        return AssertPdf(doc!);
    }

    private static async Task<PrintDocumentDto?> TryPrintAsync(ShipmentWorld w, PrintDocumentType type, Guid id, IEffectivePermissionService permissions, Guid? branch = null,
        IReadOnlySet<Guid>? allowed = null, PrintInput? input = null)
    {
        await using var db = w.T.Db(branch, allowed);
        return await Service(db, permissions).PrintAsync(type, id, input ?? Logged(), w.UserId);
    }

    /// <summary>Every P3 document renders to a PDF, also with its value columns off (the DTO already carries no value then).</summary>
    private static PrintDocumentDto AssertPdf(PrintDocumentDto doc)
    {
        var renderer = new PrintPdfRenderer();
        foreach (var format in new[] { PrintFormat.A4, PrintFormat.A5 })
        {
            var bytes = renderer.Render(doc with { Format = format }, null);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        }
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(renderer.Render(doc with { Columns = doc.Columns with { Value = false } }, null), 0, 4));
        return doc;
    }

    private static async Task<int> LogCountAsync(ShipmentWorld w)
    {
        await using var db = w.T.Db();
        return await db.PrintLogs.CountAsync();
    }

    private static async Task SetProductHsnAsync(ShipmentWorld w, string hsn)
    {
        await using var db = w.T.Db();
        (await db.Products.SingleAsync(p => p.Id == w.T.PenId)).HsnCode = hsn;
        await db.SaveChangesAsync();
    }

    private static async Task SetChallanShowValueAsync(ShipmentWorld w, bool show)
    {
        await using var db = w.T.Db();
        db.PrintSettings.Add(new PrintSettings { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, ChallanShowValue = show });
        await db.SaveChangesAsync();
    }

    /// <summary>A dispatched shipment with one consignment of 2 Box + 5 Pc (two request lines) Main store -> BLR store on the central van with driver and seal.</summary>
    private static async Task<(ShipmentWorld W, Shipment S, Consignment C)> DispatchedConsignmentAsync(bool dispatch = true)
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        await SetProductHsnAsync(w, "9608");
        var boxes = await w.ApprovedPenAsync(2m);
        var pieces = await w.T.ReloadAsync((await w.T.ApprovedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Pc, 5m))).Id);
        var s = await w.CreateShipmentAsync();
        await w.AllocateAsync(s.Id, boxes.Lines.Single().Id, w.T.Box, 2m);
        await w.AllocateAsync(s.Id, pieces.Lines.Single().Id, w.T.Pc, 5m);
        Guid vehicleId;
        await using (var db = w.T.Db())
        {
            vehicleId = await db.Vehicles.Where(v => v.StockLocationId == w.L.CentralVan).Select(v => v.Id).SingleAsync();
        }
        var leg = (await w.AddOwnVehicleAsync(s.Id, vehicleId))!.Vehicles.Single();
        await using (var db = w.T.Db())
        {
            (await db.ShipmentVehicles.SingleAsync(v => v.Id == leg.Id)).SealNumber = "SEAL-77";
            await db.SaveChangesAsync();
        }
        var planned = await w.ReloadAsync(s.Id);
        var consignment = planned.Consignments.Single();
        await w.AssignAsync(s.Id, consignment.Id, leg.Id);
        foreach (var line in consignment.Lines) await w.LoadAsync(s.Id, consignment.Id, line.Id, line.EnteredQty);
        if (dispatch) await w.DispatchAsync(s.Id);
        var reloaded = await w.ReloadAsync(s.Id);
        return (w, reloaded, reloaded.Consignments.Single());
    }

    // ---- consignment (AC35, AC36, AC37) ----

    [Fact]
    public async Task Consignment_Dispatched_IsAChallanWithSavedQuantitiesDetailsAndRule55Labels()
    {
        var (w, s, c) = await DispatchedConsignmentAsync();
        var doc = await PrintAsync(w, PrintDocumentType.Consignment, c.Id, copies: 3);

        Assert.Equal("consignment", doc.DocumentType);
        Assert.Equal("Delivery Challan – Stock Transfer", doc.Title);
        Assert.Equal(PrintLayout.Challan, doc.Layout);
        Assert.Equal(["Original for Consignee", "Duplicate for Transporter", "Triplicate for Consignor"], doc.CopyLabels);
        Assert.False(doc.IsCancelled);
        Assert.Equal("Sellora Mart", doc.Seller.Name);
        Assert.Equal("Consignee", doc.Party!.Label);
        Assert.Contains("Bengaluru", doc.Party.Name);
        Assert.Contains("Main", doc.Meta.FromLocation);
        Assert.Contains("Bengaluru", doc.Meta.ToLocation);
        Assert.Null(doc.Meta.Vehicle); // the templates do not render it: vehicle, driver, seal travel in details
        Assert.Contains(doc.Meta.Details, d => d.Label == "Vehicle" && d.Value == "VAN-C");
        Assert.Contains(doc.Meta.Details, d => d.Label == "Driver" && d.Value.Contains("Driver"));
        Assert.Contains(doc.Meta.Details, d => d is { Label: "Seal", Value: "SEAL-77" });
        Assert.Contains(doc.Meta.References, r => r.Type == "Shipment" && r.Number == s.ShipmentNo);
        Assert.Equal(2, doc.Meta.References.Count(r => r.Type == "Transfer request"));

        // Entered quantity and unit as saved, never the base-unit dispatch snapshot; snapshot name and HSN; no quantity total.
        Assert.Equal([(2m, "box"), (5m, "pc")], doc.Lines.OrderBy(l => l.UnitCode).Select(l => (l.EnteredQty, l.UnitCode)).OrderBy(x => x.Item2 == "box" ? 0 : 1));
        Assert.All(doc.Lines, l => { Assert.Equal("Pen", l.Name); Assert.Equal("9608", l.Hsn); Assert.Null(l.Group); });
        Assert.True(doc.Columns.Hsn);
        Assert.Equal(PrintLayout.Challan, doc.Layout);
        Assert.Empty(doc.TaxSummary);
        Assert.Equal("", doc.AmountInWords);
    }

    [Fact]
    public async Task Consignment_Value_IsTheDispatchBatchCost_OnlyWhenShownAndSeen()
    {
        var (w, _, c) = await DispatchedConsignmentAsync();

        var source = await PrintAsync(w, PrintDocumentType.Consignment, c.Id);
        Assert.True(source.Columns.Value);
        Assert.Equal(125m, source.Totals.Net); // 2 Box x 50 + 5 Pc x 5
        var box = source.Lines.Single(l => l.UnitCode == "box");
        Assert.Equal((50m, 100m), (box.Rate, box.LineTotal));

        // A destination-only reader (BLR) sees the challan but no cost.
        var destination = await PrintAsync(w, PrintDocumentType.Consignment, c.Id, FakeScopedPermissions.AtBranch(w.Blr, "StockTransfers.Receive"), w.Blr, new HashSet<Guid> { w.Blr });
        Assert.False(destination.Columns.Value);
        Assert.All(destination.Lines, l => Assert.Equal((0m, 0m), (l.Rate, l.LineTotal)));
        Assert.Equal(0m, destination.Totals.Net);

        // The setting off hides it for everyone.
        await SetChallanShowValueAsync(w, false);
        var off = await PrintAsync(w, PrintDocumentType.Consignment, c.Id);
        Assert.False(off.Columns.Value);
        Assert.Equal(0m, off.Totals.Net);
        Assert.All(off.Lines, l => Assert.Equal(0m, l.LineTotal));
    }

    [Fact]
    public async Task Consignment_NotYetDispatched_HasNoValueAndSaysSo()
    {
        var (w, _, c) = await DispatchedConsignmentAsync(dispatch: false);
        var doc = await PrintAsync(w, PrintDocumentType.Consignment, c.Id);
        Assert.False(doc.Columns.Value);
        Assert.Contains(doc.Meta.Details, d => d is { Label: "Dispatch", Value: "Not yet dispatched" });
        Assert.All(doc.Lines, l => Assert.Equal(0m, l.LineTotal));
    }

    [Fact]
    public async Task Consignment_RenamedProductKeepsItsSnapshot_AndAnUnbackfilledRowFallsBackToTheMaster()
    {
        var (w, _, c) = await DispatchedConsignmentAsync();
        await using (var db = w.T.Db())
        {
            (await db.Products.SingleAsync(p => p.Id == w.T.PenId)).Name = "Pen Pro";
            (await db.Products.SingleAsync(p => p.Id == w.T.PenId)).HsnCode = "0000";
            await db.SaveChangesAsync();
        }
        var snapshot = await PrintAsync(w, PrintDocumentType.Consignment, c.Id);
        Assert.All(snapshot.Lines, l => { Assert.Equal("Pen", l.Name); Assert.Equal("9608", l.Hsn); });

        await using (var db = w.T.Db())
        {
            foreach (var line in await db.StockTransferLines.ToListAsync()) { line.ProductName = null; line.HsnCode = null; } // a pre-P3 row before the backfill
            await db.SaveChangesAsync();
        }
        var legacy = await PrintAsync(w, PrintDocumentType.Consignment, c.Id);
        Assert.All(legacy.Lines, l => { Assert.Equal("Pen Pro", l.Name); Assert.Equal("0000", l.Hsn); });
    }

    [Fact]
    public async Task Consignment_Cancelled_IsNotPrintable()
    {
        var (w, s, c) = await DispatchedConsignmentAsync(dispatch: false);
        await w.CancelConsignmentAsync(s.Id, c.Id);
        await using var db = w.T.Db();
        var service = Service(db, Everyone());
        Assert.Null(await service.PrintAsync(PrintDocumentType.Consignment, c.Id, Logged(), w.UserId));
        Assert.Equal(0, await db.PrintLogs.CountAsync());
    }

    // ---- shipment (AC38) ----

    [Fact]
    public async Task Shipment_TwoConsignments_AreGroupedPerConsignmentAndDestination()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var toBlr = await w.ApprovedPenAsync(2m);
        var toMainWarehouse = await w.ApprovedPenAsync(3m, destination: w.L.MainWarehouse);
        var s = await w.CreateShipmentAsync();
        await w.AllocateAsync(s.Id, toBlr.Lines.Single().Id, w.T.Box, 2m);
        await w.AllocateAsync(s.Id, toMainWarehouse.Lines.Single().Id, w.T.Box, 3m);
        var planned = await w.ReloadAsync(s.Id);

        var doc = await PrintAsync(w, PrintDocumentType.Shipment, s.Id, copies: 3);
        Assert.Equal("Shipment Manifest", doc.Title);
        Assert.Equal(PrintLayout.Challan, doc.Layout);
        Assert.Null(doc.Party);
        Assert.Empty(doc.CopyLabels); // a manifest is not a challan
        Assert.Equal("Multiple (2)", doc.Meta.ToLocation);
        Assert.Equal(2, doc.Lines.Select(l => l.Group).Distinct().Count());
        foreach (var consignment in planned.Consignments)
        {
            Assert.Contains(doc.Lines, l => l.Group != null && l.Group.StartsWith(consignment.ConsignmentNo + " → "));
        }
        Assert.Equal(doc.Lines.Select(l => l.Group).OrderBy(g => g, StringComparer.Ordinal), doc.Lines.Select(l => l.Group)); // consignment order, header on change
        Assert.False(doc.Columns.Value); // not dispatched
        Assert.Contains(doc.Meta.Details, d => d.Value == "Not yet dispatched");
    }

    [Fact]
    public async Task Shipment_Cancelled_GetsTheWatermark_AndDropsLinesReleasedToZero()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.ApprovedPenAsync(2m);
        var s = await w.CreateShipmentAsync();
        await w.AllocateAsync(s.Id, t.Lines.Single().Id, w.T.Box, 2m);
        await w.CancelAsync(s.Id);
        var doc = await PrintAsync(w, PrintDocumentType.Shipment, s.Id);
        Assert.True(doc.IsCancelled);
        Assert.DoesNotContain(doc.Lines, l => l.EnteredQty <= 0m);
    }

    [Fact]
    public async Task Shipment_Dispatched_ShowsValuesLikeItsConsignments()
    {
        var (w, s, _) = await DispatchedConsignmentAsync();
        var doc = await PrintAsync(w, PrintDocumentType.Shipment, s.Id);
        Assert.True(doc.Columns.Value);
        Assert.Equal(125m, doc.Totals.Net);
        Assert.Contains(doc.Meta.Details, d => d is { Label: "Seal", Value: "SEAL-77" });
        Assert.Equal(Sellora.Domain.Time.BusinessTime.ToDate(s.DispatchedAt!.Value, Sellora.Domain.Time.BusinessTime.DefaultTimeZone), doc.Meta.Date);
    }

    // ---- stock transfer: request vs legacy challan (OQ1) ----

    [Fact]
    public async Task StockTransfer_Request_PrintsApprovedQuantityWithNoValueAndNoLabels()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.T.ApprovedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Box, 4m));
        await using (var db = w.T.Db())
        {
            var line = await db.StockTransferLines.SingleAsync(l => l.TransferId == t.Id);
            line.ApprovedQty = 3m; // approver cut it to 3 Box
            await db.SaveChangesAsync();
        }
        var doc = await PrintAsync(w, PrintDocumentType.StockTransfer, t.Id, copies: 3);
        Assert.Equal("Stock Transfer Request", doc.Title);
        Assert.Empty(doc.CopyLabels);
        Assert.False(doc.Columns.Value);
        Assert.Equal((3m, "box"), (doc.Lines.Single().EnteredQty, doc.Lines.Single().UnitCode));
        Assert.Equal(0m, doc.Lines.Single().LineTotal);
        Assert.Contains(doc.Meta.Details, d => d is { Label: "Status", Value: "Approved" });
        Assert.NotNull(doc.Party);
    }

    [Fact]
    public async Task StockTransfer_LegacyDispatch_IsAChallanWithDispatchQuantityAndBatchCostValue()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        await SetProductHsnAsync(w, "9608");
        var t = await w.T.ApprovedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Box, 4m));
        await w.T.DispatchAsRequestedAsync(t.Id);

        var doc = await PrintAsync(w, PrintDocumentType.StockTransfer, t.Id, copies: 3);
        Assert.Equal("Delivery Challan – Stock Transfer", doc.Title);
        Assert.Equal(["Original for Consignee", "Duplicate for Transporter", "Triplicate for Consignor"], doc.CopyLabels);
        Assert.Equal((4m, "box", "Pen", "9608"), (doc.Lines.Single().EnteredQty, doc.Lines.Single().UnitCode, doc.Lines.Single().Name, doc.Lines.Single().Hsn));
        Assert.True(doc.Columns.Value);
        Assert.Equal(200m, doc.Totals.Net); // 4 Box x 10 pc x 5
        Assert.Equal(50m, doc.Lines.Single().Rate);

        var destinationOnly = await PrintAsync(w, PrintDocumentType.StockTransfer, t.Id, FakeScopedPermissions.AtBranch(w.Blr, "StockTransfers.View"), w.Blr, new HashSet<Guid> { w.Blr });
        Assert.False(destinationOnly.Columns.Value);
        Assert.Equal(0m, destinationOnly.Totals.Net);
    }

    [Fact]
    public async Task StockTransfer_Cancelled_GetsTheWatermark()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.T.RequestedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Box, 1m));
        await using (var db = w.T.Db())
        {
            (await db.StockTransfers.SingleAsync(x => x.Id == t.Id)).Status = StockTransferStatus.Cancelled;
            await db.SaveChangesAsync();
        }
        Assert.True((await PrintAsync(w, PrintDocumentType.StockTransfer, t.Id)).IsCancelled);
    }

    [Fact]
    public async Task StockTransfer_DateOfATimestampOnlyDocument_IsInIst()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.T.RequestedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Box, 1m));
        await using (var db = w.T.Db())
        {
            (await db.StockTransfers.SingleAsync(x => x.Id == t.Id)).CreatedAt = new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero); // 01:30 on the 5th in IST
            await db.SaveChangesAsync();
        }
        Assert.Equal(new DateOnly(2026, 12, 5), (await PrintAsync(w, PrintDocumentType.StockTransfer, t.Id)).Meta.Date);
        Assert.Equal(new DateOnly(2026, 12, 4), Sellora.Domain.Time.BusinessTime.ToDate(new DateTimeOffset(2026, 12, 4, 18, 29, 0, TimeSpan.Zero), Sellora.Domain.Time.BusinessTime.DefaultTimeZone));
    }

    // ---- send-back ----

    private static async Task<(ShipmentWorld W, ConsignmentSendBack SendBack, Consignment C)> SendBackAsync()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        await SetProductHsnAsync(w, "9608");
        var (ready, _) = await w.ReadyAsync(boxes: 5m);
        var c = ready.Consignments.Single();
        await w.DispatchAsync(ready.Id);
        var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 3m, damaged: 1m, rejected: 1m);
        await w.PostAsync(c.Id, receipt!.Id);
        await using var db = w.T.Db(w.Blr);
        var sb = await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).CreateSendBackAsync(
            c.Id, new CreateSendBackInput([new SendBackLineInput(c.Lines.Single().Id, DispositionBucket.Damaged, 1m)], "broken seal", null), w.UserId);
        return (w, sb!, c);
    }

    [Fact]
    public async Task SendBack_IsAGoodsReturnChallanFromTheSendingBranchToTheWarehouse()
    {
        var (w, sb, c) = await SendBackAsync();
        var doc = await PrintAsync(w, PrintDocumentType.SendBack, sb.Id, copies: 2);

        Assert.Equal("Delivery Challan – Goods Return", doc.Title);
        Assert.Equal($"{c.ConsignmentNo}-SB{sb.Sequence}", doc.Meta.Number);
        Assert.Equal(["Original for Consignee", "Duplicate for Transporter"], doc.CopyLabels);
        Assert.Contains("Bengaluru", doc.Meta.FromLocation);
        Assert.Contains("Main", doc.Party!.Name); // consignee = the shipment source
        Assert.Contains("(Damaged)", doc.Lines.Single().Name);
        Assert.Equal((1m, "box", "9608"), (doc.Lines.Single().EnteredQty, doc.Lines.Single().UnitCode, doc.Lines.Single().Hsn));
        Assert.Contains(doc.Meta.References, r => r.Type == "Consignment" && r.Number == c.ConsignmentNo && r.Date != null);
        Assert.Contains(doc.Meta.References, r => r.Type == "Return shipment");
        Assert.True(doc.Columns.Value);
        Assert.Equal(50m, doc.Lines.Single().LineTotal); // 10 pc x average dispatch cost 5
        Assert.False(doc.IsCancelled);
    }

    [Fact]
    public async Task SendBack_Cancelled_GetsTheWatermark()
    {
        var (w, sb, _) = await SendBackAsync();
        await using (var db = w.T.Db(w.Blr))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).CancelSendBackAsync(sb.Id, w.UserId);
        }
        Assert.True((await PrintAsync(w, PrintDocumentType.SendBack, sb.Id)).IsCancelled);
    }

    /// <summary>The send-back's return shipment, dispatched (it leaves the sending branch BLR; the ORIGINAL shipment belongs to Main).</summary>
    private static async Task<Guid> DispatchedReturnShipmentAsync(ShipmentWorld w, ConsignmentSendBack sb)
    {
        Assert.NotNull(await w.DispatchAsync(sb.ReturnShipmentId, branch: w.Blr));
        return sb.ReturnShipmentId;
    }

    [Fact]
    public async Task ReturnShipmentManifest_ReaderWithSourceCostAtTheReturnBranchOnly_GetsNoValueAtAll()
    {
        var (w, sb, _) = await SendBackAsync();
        var returnShipment = await DispatchedReturnShipmentAsync(w, sb);

        // FI-D28: send-back rows are valued at the original shipment's dispatch cost; BLR is visible, the original shipment's branch (Main) is not.
        var doc = await PrintAsync(w, PrintDocumentType.Shipment, returnShipment, branch: w.Blr, allowed: new HashSet<Guid> { w.Blr });

        Assert.False(doc.Columns.Value);
        Assert.NotEmpty(doc.Lines);
        Assert.All(doc.Lines, l => Assert.Equal((0m, 0m), (l.Rate, l.LineTotal)));
        Assert.Equal(0m, doc.Totals.Net);
    }

    [Fact]
    public async Task ReturnShipmentManifest_ReaderWithSourceCostAtBothBranches_GetsTheOriginalDispatchCost()
    {
        var (w, sb, _) = await SendBackAsync();
        var returnShipment = await DispatchedReturnShipmentAsync(w, sb);

        var doc = await PrintAsync(w, PrintDocumentType.Shipment, returnShipment, branch: w.Blr, allowed: new HashSet<Guid> { w.Blr, w.Main });

        Assert.True(doc.Columns.Value);
        Assert.Equal(50m, doc.Lines.Single().LineTotal); // 10 pc x average dispatch cost 5
        Assert.Equal(50m, doc.Totals.Net);
    }

    // ---- stock adjustment (AC39) ----

    [Fact]
    public async Task StockAdjustment_DecreaseDrawingTwoBatches_ValuesTheSumOfBatchCost()
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        // The world already holds 100 kg at cost 10; a second batch of 10 kg at 12 makes a 105 kg removal draw from both.
        await w.L.BuyAsync(w.Main, w.L.MainStore, 10m, 12m);
        var adjustment = await w.L.AdjustAsync(w.Main, w.L.MainStore, AdjustmentDirection.Decrease, 105m);

        decimal expected;
        await using (var db = w.T.Db())
        {
            var rows = await (from m in db.StockMovements join b in db.PurchaseBatches on m.PurchaseBatchId equals b.Id where m.ReferenceId == adjustment.Id select new { m.QuantityBaseUnits, b.UnitCost }).ToListAsync();
            Assert.Equal(2, rows.Count); // two batches drawn
            expected = Math.Round(rows.Sum(r => Math.Abs(r.QuantityBaseUnits) * r.UnitCost), 2);
            (await db.Products.SingleAsync(p => p.Id == adjustment.ProductId)).Name = "Renamed later";
            await db.SaveChangesAsync();
        }
        Assert.True(expected > 0);

        var doc = await PrintAsync(w, PrintDocumentType.StockAdjustment, adjustment.Id);
        Assert.Equal("Stock Adjustment Note", doc.Title);
        Assert.Equal(PrintLayout.Challan, doc.Layout);
        Assert.Equal(expected, doc.Totals.Net);
        Assert.Equal(expected, doc.Lines.Single().LineTotal);
        Assert.Equal(105m, doc.Lines.Single().EnteredQty);
        Assert.NotEqual("Renamed later", doc.Lines.Single().Name); // the adjustment's own snapshot
        Assert.Contains(doc.Meta.Details, d => d is { Label: "Direction", Value: "Decrease" });
        Assert.Contains(doc.Meta.Details, d => d.Label == "Location");
        Assert.Empty(doc.CopyLabels);
        Assert.False(doc.Columns.Hsn);
        Assert.True(doc.Columns.Value);
    }

    [Fact]
    public async Task StockAdjustment_Increase_ValuesEnteredCost_EvenWithChallanValueOff()
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        await SetChallanShowValueAsync(w, false);
        var adjustment = await w.L.AdjustAsync(w.Main, w.L.MainStore, AdjustmentDirection.Increase, 4m); // entered cost 12
        var doc = await PrintAsync(w, PrintDocumentType.StockAdjustment, adjustment.Id);
        Assert.Equal(48m, doc.Totals.Net);
        Assert.Equal(12m, doc.Lines.Single().Rate);
        Assert.True(doc.Columns.Value);
    }

    // ---- expense (AC39) ----

    private static async Task<Expense> ExpenseAsync(ShipmentWorld w, Guid? branch, string currencyCode = "USD", ExpenseStatus status = ExpenseStatus.Active)
    {
        await using var db = w.T.Db();
        var currency = await db.Currencies.SingleOrDefaultAsync(c => c.Code == currencyCode) ?? new Currency { Id = Guid.NewGuid(), Code = currencyCode, Name = currencyCode, Symbol = "$" };
        if (db.Entry(currency).State == EntityState.Detached) db.Currencies.Add(currency);
        var category = new ExpenseCategory { Id = Guid.NewGuid(), Name = "Rent" };
        var expense = new Expense
        {
            Id = Guid.NewGuid(), ExpenseNo = "EXP-0001", BranchId = branch, CategoryId = category.Id, ExpenseDate = new DateOnly(2026, 11, 30), CurrencyId = currency.Id,
            Amount = 1250.50m, ExchangeRateToBase = 83.2m, BaseAmount = 104041.6m, PaymentMethod = PaymentMethod.BankTransfer, Reference = "INV-77", Notes = "November",
            Status = status, CreatedByUserId = w.UserId,
        };
        db.AddRange(category, expense);
        await db.SaveChangesAsync();
        return expense;
    }

    [Fact]
    public async Task Expense_IsAVoucherInItsOwnCurrencyWithAmountInWords()
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        var expense = await ExpenseAsync(w, null);
        var doc = await PrintAsync(w, PrintDocumentType.Expense, expense.Id);

        Assert.Equal("Expense Voucher", doc.Title);
        Assert.Equal(PrintLayout.Voucher, doc.Layout);
        Assert.Null(doc.Party);
        Assert.Equal("USD", doc.Currency.Code);
        Assert.Equal(83.2m, doc.Currency.Rate);
        Assert.Equal(1250.50m, doc.Totals.Net);
        Assert.Equal("Rent – November", doc.Lines.Single().Name);
        Assert.Equal(1250.50m, doc.Lines.Single().LineTotal);
        Assert.False(string.IsNullOrWhiteSpace(doc.AmountInWords));
        Assert.Contains(doc.Meta.References, r => r.Type == "Reference" && r.Number == "INV-77");
        Assert.Contains(doc.Meta.Details, d => d is { Label: "Payment method", Value: "Bank Transfer" });
        Assert.Equal("Company", doc.Meta.BranchName); // no branch: the company header
        Assert.Equal(new DateOnly(2026, 11, 30), doc.Meta.Date);
        Assert.False(doc.IsCancelled);
    }

    [Fact]
    public async Task Expense_Cancelled_GetsTheWatermark()
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        var expense = await ExpenseAsync(w, w.Main, "INR", ExpenseStatus.Cancelled);
        var doc = await PrintAsync(w, PrintDocumentType.Expense, expense.Id);
        Assert.True(doc.IsCancelled);
        Assert.Equal("Main", doc.Meta.BranchName);
    }

    // ---- access (AC40, PD-D43) ----

    [Fact]
    public async Task Access_TransferIsVisibleFromItsSourceAndDestinationBranch_NotFromAnUnrelatedOne()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.T.RequestedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Box, 1m));

        Assert.NotNull(await TryPrintAsync(w, PrintDocumentType.StockTransfer, t.Id, FakeScopedPermissions.AtBranch(w.Blr, "StockTransfers.View"), w.Blr, new HashSet<Guid> { w.Blr }));
        Assert.NotNull(await TryPrintAsync(w, PrintDocumentType.StockTransfer, t.Id, FakeScopedPermissions.AtBranch(w.Main, "StockTransfers.View"), w.Main, new HashSet<Guid> { w.Main }));

        // The permission is held, but only at a branch the transfer does not touch: 403 and nothing logged beyond the two prints above.
        var before = await LogCountAsync(w);
        await Assert.ThrowsAsync<PrintForbiddenException>(() => TryPrintAsync(w, PrintDocumentType.StockTransfer, t.Id, FakeScopedPermissions.AtBranch(Guid.NewGuid(), "StockTransfers.View")));
        Assert.Equal(before, await LogCountAsync(w));
    }

    [Fact]
    public async Task Access_ShipmentWithoutBranch_NeedsACompanyLevelReader()
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        var s = await w.CreateShipmentAsync(w.L.CompanyWarehouse);

        var company = await PrintAsync(w, PrintDocumentType.Shipment, s.Id);
        Assert.Equal("Company", company.Meta.BranchName);
        Assert.Equal("Sellora Mart", company.Seller.Name);

        var branchReader = FakeScopedPermissions.AtBranch(w.Main, "Shipments.View");
        Assert.Null(await TryPrintAsync(w, PrintDocumentType.Shipment, s.Id, branchReader));                                         // unrestricted scope, branch-level permission
        Assert.Null(await TryPrintAsync(w, PrintDocumentType.Shipment, s.Id, branchReader, w.Main, new HashSet<Guid> { w.Main })); // the Shipment query filter
        Assert.Equal(0, await LogCountAsync(w));
    }

    [Fact]
    public async Task Access_ConsignmentFollowsTheReadApi_DestinationSeesItHiddenOnesAre404WithNoLog()
    {
        var (w, _, c) = await DispatchedConsignmentAsync();

        var destination = FakeScopedPermissions.AtBranch(w.Blr, "StockTransfers.Receive");
        Assert.NotNull(await TryPrintAsync(w, PrintDocumentType.Consignment, c.Id, destination, w.Blr, new HashSet<Guid> { w.Blr }));
        var logs = await LogCountAsync(w);
        Assert.Equal(1, logs);

        // A reader at the source branch with a receive permission only: no outgoing (no Shipments.View), and the destination is not theirs.
        var stranger = FakeScopedPermissions.AtBranch(w.Main, "StockTransfers.Receive");
        Assert.Null(await TryPrintAsync(w, PrintDocumentType.Consignment, c.Id, stranger, w.Main, new HashSet<Guid> { w.Main }));
        Assert.Equal(logs, await LogCountAsync(w));

        // An access check that says no is a 404 whatever the rest (options, logs, PDF).
        await using var db = w.T.Db();
        var service = Service(db, Everyone(), new DenyAll());
        Assert.Null(await service.GetOptionsAsync(PrintDocumentType.Consignment, c.Id));
        Assert.Null(await service.PrintPdfAsync(PrintDocumentType.Consignment, c.Id, Logged(), w.UserId));
        Assert.Null(await service.GetLogsAsync(PrintDocumentType.Consignment, c.Id));
        Assert.Equal(logs, await LogCountAsync(w));
    }

    [Fact]
    public async Task Access_SendBackIsVisibleToTheWarehouseAndTheSendingBranchOnly()
    {
        var (w, sb, _) = await SendBackAsync();

        Assert.NotNull(await TryPrintAsync(w, PrintDocumentType.SendBack, sb.Id, FakeScopedPermissions.AtBranch(w.Blr, "StockTransfers.Receive"), w.Blr, new HashSet<Guid> { w.Blr })); // sending
        Assert.NotNull(await TryPrintAsync(w, PrintDocumentType.SendBack, sb.Id, FakeScopedPermissions.AtBranch(w.Main, "StockTransfers.Receive"), w.Main, new HashSet<Guid> { w.Main })); // returning
        var logs = await LogCountAsync(w);

        await using var db = w.T.Db();
        Assert.Null(await Service(db, Everyone(), new DenyAll()).PrintAsync(PrintDocumentType.SendBack, sb.Id, Logged(), w.UserId));
        Assert.Equal(logs, await LogCountAsync(w));
    }

    [Theory]
    [InlineData(PrintDocumentType.StockTransfer)]
    [InlineData(PrintDocumentType.Shipment)]
    [InlineData(PrintDocumentType.Consignment)]
    [InlineData(PrintDocumentType.SendBack)]
    [InlineData(PrintDocumentType.StockAdjustment)]
    [InlineData(PrintDocumentType.Expense)]
    public async Task ThermalFormats_AreRejectedOnTheFormatField(PrintDocumentType type)
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        await using var db = w.T.Db();
        var service = Service(db, Everyone());
        foreach (var format in new[] { PrintFormat.T80, PrintFormat.T112 })
        {
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => service.PrintAsync(type, Guid.NewGuid(), Logged(format), w.UserId));
            Assert.Equal("format", ex.Field);
        }
        Assert.Equal([PrintFormat.A4, PrintFormat.A5], PrintFormats.Allowed(type));
    }

    private sealed class DenyAll : IPrintAccessCheck
    {
        public Task<bool> CanViewAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default) => Task.FromResult(false);
    }

    // ---- copy labels (PD-D46) ----

    [Fact]
    public void CopyLabelsFor_Rule55ForChallanTypes_Rule48ForTaxDocuments_NoneForTheRest()
    {
        string[] rule55 = ["Original for Consignee", "Duplicate for Transporter", "Triplicate for Consignor"];
        foreach (var type in new[] { PrintDocumentType.StockTransfer, PrintDocumentType.Consignment, PrintDocumentType.SendBack }) Assert.Equal(rule55, PrintDefaults.CopyLabelsFor(type));
        foreach (var type in new[] { PrintDocumentType.SalesInvoice, PrintDocumentType.Purchase, PrintDocumentType.SalesReturn, PrintDocumentType.PurchaseReturn })
        {
            Assert.Equal(PrintDefaults.CopyLabels, PrintDefaults.CopyLabelsFor(type));
        }
        foreach (var type in new[] { PrintDocumentType.Shipment, PrintDocumentType.StockAdjustment, PrintDocumentType.Expense }) Assert.Empty(PrintDefaults.CopyLabelsFor(type));
        Assert.Equal(1, PrintDefaults.Copies); // default copies stay 1
    }

    // ---- write-path snapshots (task 5) ----

    [Fact]
    public async Task TransferRequest_SnapshotsProductNameAndHsn_ProductThenSubcategory()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        await SetProductHsnAsync(w, "9608");
        var withProductHsn = await w.T.RequestedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Box, 1m));

        Guid subId;
        await using (var db = w.T.Db())
        {
            var category = new ProductCategory { Id = Guid.NewGuid(), Code = "STAT", Name = "Stationery", CreatedAt = DateTime.UtcNow };
            var sub = new ProductSubcategory { Id = Guid.NewGuid(), CategoryId = category.Id, Code = "PEN", Name = "Pens", HsnCode = "96081000", CreatedAt = DateTime.UtcNow };
            subId = sub.Id;
            var pen = await db.Products.SingleAsync(p => p.Id == w.T.PenId);
            pen.CategoryId = category.Id;
            pen.SubcategoryId = sub.Id;
            pen.HsnCode = null;
            db.AddRange(category, sub);
            await db.SaveChangesAsync();
        }
        var withSubcategoryHsn = await w.T.RequestedAsync(w.L.MainStore, w.L.BlrStore, w.T.Pen(w.T.Pc, 5m));

        await using var verify = w.T.Db();
        var first = await verify.StockTransferLines.SingleAsync(l => l.TransferId == withProductHsn.Id);
        var second = await verify.StockTransferLines.SingleAsync(l => l.TransferId == withSubcategoryHsn.Id);
        Assert.Equal(("Pen", "9608"), (first.ProductName, first.HsnCode));
        Assert.Equal(("Pen", "96081000"), (second.ProductName, second.HsnCode));
        Assert.NotEqual(Guid.Empty, subId);
    }

    [Fact]
    public async Task Adjustment_SnapshotsTheProductNameAtCreation()
    {
        var w = await ShipmentWorld.CreateAsync(0m);
        var adjustment = await w.L.AdjustAsync(w.Main, w.L.MainStore, AdjustmentDirection.Increase, 2m);
        await using var db = w.T.Db();
        var saved = await db.StockAdjustments.Include(a => a.Product).SingleAsync(a => a.Id == adjustment.Id);
        Assert.Equal(saved.Product.Name, saved.ProductName);
    }

    [Fact]
    public void Dto_P3AdditionsDefault_ToInvoiceLayoutValueTrueNoDetailsNoGroup()
    {
        var meta = new PrintMetaDto("N", new DateOnly(2026, 1, 1), "B", [], null, null, null, "me");
        Assert.Empty(meta.Details);
        Assert.True(new PrintColumnsDto(true, false, false, false).Value);
        Assert.Null(new PrintLineDto(1, "x", null, 1, "pc", 0, null, 0, 0, 0, 0, 0).Group);
    }
}

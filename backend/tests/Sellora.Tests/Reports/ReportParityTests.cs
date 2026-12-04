using Sellora.Domain.Printing;

namespace Sellora.Tests.Reports;

/// <summary>
/// Browser/PDF cell parity for reports (print-documents P4a, AC41/AC42, PD-D50). The fixture and the expected strings are the SAME literals asserted by the browser page in
/// frontend/src/app/features/print/report-print-parity.spec.ts. If one side changes, both specs must.
/// </summary>
public class ReportParityTests
{
    private static ReportPrintColumn Col(string key, string kind, int? decimals = null) => new(key, key, "right", kind, null, decimals);

    [Fact]
    public void ReportFormat_FormatsTheSharedFixtureLikeTheBrowser()
    {
        var currency = new ReportPrintCurrency("INR", "₹", 2);
        var money = Col("money", ReportColumnKinds.Money);
        var qty = Col("qty", ReportColumnKinds.Qty, 3);
        var date = Col("date", ReportColumnKinds.Date);
        var pct = Col("pct", ReportColumnKinds.Percent);
        var integer = Col("int", ReportColumnKinds.Int);
        ReportPrintRow Row(decimal m, decimal q, string? d, decimal p, decimal i, int? qtyOverride) =>
            new(new Dictionary<string, object?> { ["money"] = m, ["qty"] = q, ["date"] = d, ["pct"] = p, ["int"] = i }, null,
                qtyOverride is { } o ? new Dictionary<string, int> { ["qty"] = o } : null);

        var rows = new[]
        {
            Row(1234567.5m, 1.5m, "2026-11-06", 12.5m, 1234567m, null),
            Row(2.5m, 7m, "2026-01-31", 0m, 0m, 0),
            Row(-1234.5m, 0.5m, null, 5m, 100m, 0),
            Row(-0.001m, 50.5m, "2026-12-04", 18m, 12345m, 3),
        };
        string[][] expected =
        [
            ["12,34,567.50", "1.500", "06-11-2026", "12.50%", "12,34,567"],
            ["2.50", "7", "31-01-2026", "0.00%", "0"],
            ["-1,234.50", "1", "", "5.00%", "100"],
            ["0.00", "50.500", "04-12-2026", "18.00%", "12,345"],
        ];

        for (var r = 0; r < rows.Length; r++)
        {
            string[] actual = [.. new[] { money, qty, date, pct, integer }.Select(c => ReportFormat.Cell(rows[r].Cells[c.Key], c, currency, rows[r]))];
            Assert.Equal(expected[r], actual);
        }
    }

    [Fact]
    public void Money_HalfRoundsAwayFromZeroOnTheDecimal()
    {
        Assert.Equal("2.68", ReportFormat.Money(2.675m, 2)); // the browser prints 2.67 today: see the it.fails in report-print-parity.spec.ts
    }
}

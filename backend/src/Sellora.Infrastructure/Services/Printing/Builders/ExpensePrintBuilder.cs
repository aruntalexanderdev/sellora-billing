using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Expense print model: an "Expense Voucher" in the expense's own currency from its saved amount and rate, with the amount in words. One row: the category (and notes). No
/// party. A branch-less expense gets the company header. Cancelled = Status Cancelled. Locations and categories are read live (masters, PD-D29).
/// </summary>
public sealed class ExpensePrintBuilder(SelloraDbContext db) : IPrintDocumentBuilder
{
    public const string Title = "Expense Voucher";

    public PrintDocumentType DocumentType => PrintDocumentType.Expense;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        // The Expense Branch filter: a branch-less expense is visible to every holder of the permission.
        await db.Expenses.AsNoTracking().Where(e => e.Id == documentId).Select(e => new PrintDocumentHead(e.BranchId, e.ExpenseNo, null, false)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var e = await db.Expenses.AsNoTracking().Include(x => x.Category).Include(x => x.Currency).Include(x => x.CreatedByUser).SingleAsync(x => x.Id == documentId, ct);
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, e.BranchId, [], ct);
        var currency = PrintBuilderCommon.BuildCurrency(ctx, e.Currency, e.ExchangeRateToBase);

        var particulars = PrintBuilderCommon.Clean(e.Notes) is { } notes ? $"{e.Category.Name} – {notes}" : e.Category.Name;
        var line = new PrintLineDto(1, particulars, null, 1m, "", e.Amount, null, 0m, e.Amount, 0m, 0m, e.Amount);
        var totals = new PrintTotalsDto(e.Amount, 0m, 0m, 0m, null, e.Amount, e.Amount, 0m, null);

        var references = new List<PrintReferenceDto>();
        if (PrintBuilderCommon.Clean(e.Reference) is { } reference) references.Add(new PrintReferenceDto("Reference", reference, null));
        var details = new List<PrintDetailDto> { new("Payment method", Regex.Replace(e.PaymentMethod.ToString(), "(?<=[a-z])(?=[A-Z])", " ")) };

        var meta = new PrintMetaDto(e.ExpenseNo, e.ExpenseDate, ctx.BranchName, references, null, null, null, PrintBuilderCommon.FullName(e.CreatedByUser)) { Details = details };
        return new PrintDocumentDto(PrintFormats.ToSlug(DocumentType), context.Format, Title, [], context.CopyNo, context.CopyNo >= 2, e.Status == ExpenseStatus.Cancelled,
            PrintBuilderCommon.BuildSeller(ctx, s), null, meta, [line], [], totals, currency, AmountInWords.Convert(e.Amount, CurrencyWords.For(currency.Code)), null, null,
            s.FooterText, null, PrintBuilderCommon.SignatureLabel(s), new PrintColumnsDto(false, false, false, false))
        {
            Layout = PrintLayout.Voucher,
        };
    }
}

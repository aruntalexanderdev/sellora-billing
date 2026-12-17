using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing;

/// <summary>Branch row, else company row, else <see cref="PrintDefaults"/>; every setting is nullable and null inherits (PD-D19, BR3). Reads only.</summary>
public sealed class PrintSettingsResolver(SelloraDbContext db) : IPrintSettingsResolver
{
    public async Task<EffectivePrintSettings> ResolveAsync(Guid? branchId, CancellationToken ct = default)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var rows = await db.PrintSettings.AsNoTracking().Include(p => p.DocumentTypes)
            .Where(p => p.CompanyId == companyId && (p.BranchId == null || p.BranchId == branchId))
            .ToListAsync(ct);
        var company = rows.FirstOrDefault(r => r.BranchId == null);
        var branch = branchId is null ? null : rows.FirstOrDefault(r => r.BranchId == branchId);
        return Merge(branch, company);
    }

    public static EffectivePrintSettings Merge(PrintSettings? branch, PrintSettings? company)
    {
        static string? Text(string? b, string? c) => !string.IsNullOrWhiteSpace(b) ? b : !string.IsNullOrWhiteSpace(c) ? c : null;
        static bool Flag(bool? b, bool? c, bool system) => b ?? c ?? system;

        var types = new List<EffectiveDocumentTypeSettings>();
        foreach (var type in Enum.GetValues<PrintDocumentType>())
        {
            var b = branch?.DocumentTypes.FirstOrDefault(d => d.DocumentType == type);
            var c = company?.DocumentTypes.FirstOrDefault(d => d.DocumentType == type);
            // A stored format that is no longer allowed for the type falls back, so a past setting can never produce a refused print.
            var format = b?.DefaultFormat ?? c?.DefaultFormat;
            if (format is not { } f || !PrintFormats.IsAllowed(type, f)) f = PrintFormats.SystemDefault(type);
            var copies = b?.Copies ?? c?.Copies ?? PrintDefaults.Copies;
            types.Add(new EffectiveDocumentTypeSettings(type, f, Math.Clamp(copies, (short)1, PrintDefaults.MaxCopies),
                b?.CopyLabelsEnabled ?? c?.CopyLabelsEnabled ?? PrintDefaults.CopyLabelsEnabled(type)));
        }

        return new EffectivePrintSettings(
            Text(branch?.HeaderLines, company?.HeaderLines), Text(branch?.FooterText, company?.FooterText), Text(branch?.TermsText, company?.TermsText),
            Text(branch?.SignatureLabel, company?.SignatureLabel),
            Text(branch?.BankAccountName, company?.BankAccountName), Text(branch?.BankName, company?.BankName), Text(branch?.BankAccountNumber, company?.BankAccountNumber),
            Text(branch?.BankIfsc, company?.BankIfsc), Text(branch?.BankBranchName, company?.BankBranchName),
            branch?.UpiFinancialAccountId ?? company?.UpiFinancialAccountId, branch?.LogoId ?? company?.LogoId,
            Flag(branch?.ShowLogo, company?.ShowLogo, PrintDefaults.ShowLogo), Flag(branch?.ShowBankDetails, company?.ShowBankDetails, PrintDefaults.ShowBankDetails),
            Flag(branch?.ShowUpiQr, company?.ShowUpiQr, PrintDefaults.ShowUpiQr), Flag(branch?.ShowHsn, company?.ShowHsn, PrintDefaults.ShowHsn),
            Flag(branch?.ShowDiscount, company?.ShowDiscount, PrintDefaults.ShowDiscount), Flag(branch?.ShowYouSaved, company?.ShowYouSaved, PrintDefaults.ShowYouSaved),
            Flag(branch?.ShowSignature, company?.ShowSignature, PrintDefaults.ShowSignature), Flag(branch?.ShowTerms, company?.ShowTerms, PrintDefaults.ShowTerms),
            Flag(branch?.ChallanShowValue, company?.ChallanShowValue, PrintDefaults.ChallanShowValue), types,
            Flag(branch?.ShowPoweredBy, company?.ShowPoweredBy, PrintDefaults.ShowPoweredBy),
            Flag(branch?.ShowMrp, company?.ShowMrp, PrintDefaults.ShowMrp),
            Flag(branch?.ShowPriceLevel, company?.ShowPriceLevel, PrintDefaults.ShowPriceLevel));
    }
}

using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing;

/// <summary>
/// One request authorises, builds and logs (PD-D22). The document is read through the existing branch query filters first, so one outside the caller's
/// branches is 404 before any lock or log. A print takes a per-document advisory lock, numbers the copy MAX+1 and inserts the log row in one transaction;
/// the unique (company, type, document, copy) index is the backstop (23505 retries once).
/// </summary>
public sealed class PrintService(
    SelloraDbContext db, IEffectivePermissionService permissions, IPrintSettingsResolver resolver,
    IEnumerable<IPrintDocumentBuilder> builders, IPrintPdfRenderer pdf, IPrintAccessCheck? access = null) : IPrintService
{
    /// <summary>View permission per document type (spec "API contract"); any-of for the multi-permission types. Vouchers are deferred (OP-002).</summary>
    private static readonly IReadOnlyDictionary<PrintDocumentType, string[]> ViewPermissions = new Dictionary<PrintDocumentType, string[]>
    {
        [PrintDocumentType.SalesInvoice] = ["Sales.View"],
        [PrintDocumentType.SalesReturn] = ["Sales.View"],
        [PrintDocumentType.Purchase] = ["Purchase.View"],
        [PrintDocumentType.PurchaseReturn] = ["Purchase.View"],
        [PrintDocumentType.StockTransfer] = ["StockTransfers.View"],
        [PrintDocumentType.Shipment] = ["Shipments.View"],
        [PrintDocumentType.SendBack] = ["Shipments.View", "StockTransfers.Receive", "StockTransfers.View"],
        [PrintDocumentType.Consignment] = ["Shipments.View", "StockTransfers.Receive", "StockTransfers.View"],
        [PrintDocumentType.StockAdjustment] = ["Inventory.View"],
        [PrintDocumentType.Expense] = ["Expenses.View"],
        [PrintDocumentType.ReceiptVoucher] = ["FinancialTransactions.View"],
        [PrintDocumentType.PaymentVoucher] = ["FinancialTransactions.View"],
    };

    public async Task<PrintOptionsDto?> GetOptionsAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default)
    {
        var (builder, set) = await PrepareAsync(type, ct);
        var head = await FindAuthorisedAsync(builder, set, type, documentId, ct);
        if (head is null) return null;
        var settings = await resolver.ResolveAsync(head.BranchId, ct);
        var effective = settings.For(type);
        var next = await NextCopyNoAsync(type, documentId, ct);
        return new PrintOptionsDto(PrintFormats.Allowed(type), effective.DefaultFormat, effective.Copies, next);
    }

    public async Task<PrintDocumentDto?> PrintAsync(PrintDocumentType type, Guid documentId, PrintInput input, Guid userId, CancellationToken ct = default) =>
        (await RunAsync(type, documentId, input, userId, PrintOutput.Browser, ct))?.Document;

    public async Task<PrintPdfResult?> PrintPdfAsync(PrintDocumentType type, Guid documentId, PrintInput input, Guid userId, CancellationToken ct = default)
    {
        // A PDF download is always logged, whatever the preview flag says.
        var run = await RunAsync(type, documentId, input with { Preview = false }, userId, PrintOutput.Pdf, ct);
        if (run is null) return null;
        byte[]? logo = run.Document.Seller.LogoId is { } logoId
            ? await db.PrintLogos.AsNoTracking().Where(l => l.Id == logoId).Select(l => l.Content).FirstOrDefaultAsync(ct)
            : null;
        // The log row is already committed: it records the request (PD-D13), so a render failure still leaves it. Rendering is CPU-bound,
        // so it runs off the request thread and at most one render per core runs at a time.
        await PdfRenderGate.WaitAsync(ct);
        try
        {
            var document = run.Document;
            var bytes = await Task.Run(() => pdf.Render(document, logo), ct);
            return new PrintPdfResult(bytes, SafeFileName(document.Meta.Number) + ".pdf");
        }
        finally
        {
            PdfRenderGate.Release();
        }
    }

    private static readonly SemaphoreSlim PdfRenderGate = new(Math.Max(1, Environment.ProcessorCount), Math.Max(1, Environment.ProcessorCount));

    public async Task<IReadOnlyList<PrintLogDto>?> GetLogsAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default)
    {
        var (builder, set) = await PrepareAsync(type, ct);
        if (await FindAuthorisedAsync(builder, set, type, documentId, ct) is null) return null;
        return await db.PrintLogs.AsNoTracking()
            .Where(l => l.DocumentType == type && l.DocumentId == documentId)
            .OrderBy(l => l.CopyNo)
            .Select(l => new PrintLogDto(l.Id, PrintFormats.ToSlug(l.DocumentType), l.DocumentId, l.DocumentNumber, l.Format, l.Output, l.CopyNo, l.Copies, l.PrintedAt, l.PrintedByUserId,
                db.Users.Where(u => u.Id == l.PrintedByUserId).Select(u => u.FirstName + " " + u.LastName).FirstOrDefault()))
            .ToListAsync(ct);
    }

    private sealed record Run(PrintDocumentDto Document);

    private async Task<Run?> RunAsync(PrintDocumentType type, Guid documentId, PrintInput input, Guid userId, PrintOutput output, CancellationToken ct)
    {
        var (builder, set) = await PrepareAsync(type, ct);
        if (!PrintFormats.IsAllowed(type, input.Format))
        {
            throw new DomainValidationException("format", $"{input.Format} is not available for this document. Allowed: {string.Join(", ", PrintFormats.Allowed(type))}.");
        }
        if (input.Copies is { } c && (c < 1 || c > PrintDefaults.MaxCopies))
        {
            throw new DomainValidationException("copies", $"Copies must be between 1 and {PrintDefaults.MaxCopies}.");
        }

        // Authorisation and branch scope come first: nothing below (lock, log) runs for a document the caller cannot see.
        var head = await FindAuthorisedAsync(builder, set, type, documentId, ct);
        if (head is null) return null;

        var settings = await resolver.ResolveAsync(head.BranchId, ct);
        var effective = settings.For(type);
        var copies = input.Copies ?? effective.Copies;
        IReadOnlyList<string> labels = effective.CopyLabelsEnabled ? PrintDefaults.CopyLabelsFor(type).Take(copies).ToList() : [];

        if (input.Preview)
        {
            var next = await NextCopyNoAsync(type, documentId, ct);
            return new Run(await builder.BuildAsync(documentId, new PrintBuildContext(input.Format, next, labels, settings), ct));
        }

        for (var attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            try
            {
                await using var tx = await StockLocks.BeginAsync(db, ct);
                if (db.Database.IsRelational())
                {
                    // Per-document key: concurrent prints of one document queue, so MAX+1 is race-free.
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"print:" + documentId}, 0))", ct);
                }
                var copyNo = await NextCopyNoAsync(type, documentId, ct);
                db.PrintLogs.Add(new PrintLog
                {
                    Id = Guid.NewGuid(), CompanyId = db.CompanyContext.RequireCompanyId(), BranchId = head.BranchId, DocumentType = type, DocumentId = documentId,
                    DocumentNumber = head.Number, Format = input.Format, Output = output, CopyNo = copyNo, Copies = (short)copies, PrintedAt = DateTimeOffset.UtcNow, PrintedByUserId = userId,
                });
                await db.SaveChangesAsync(ct);
                var document = await builder.BuildAsync(documentId, new PrintBuildContext(input.Format, copyNo, labels, settings), ct);
                if (tx is not null) await tx.CommitAsync(ct);
                return new Run(document);
            }
            catch (DbUpdateException ex) when (attempt == 1 && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Backstop of the unique (company, type, document, copy) index: take the next number once more.
            }
        }
    }

    private async Task<int> NextCopyNoAsync(PrintDocumentType type, Guid documentId, CancellationToken ct) =>
        (await db.PrintLogs.Where(l => l.DocumentType == type && l.DocumentId == documentId).MaxAsync(l => (int?)l.CopyNo, ct) ?? 0) + 1;

    private async Task<(IPrintDocumentBuilder Builder, EffectivePermissionSet Set)> PrepareAsync(PrintDocumentType type, CancellationToken ct)
    {
        if (!PrintFormats.IsPrintableNow(type))
        {
            throw new DomainValidationException("docType", "This document type is not printable yet.");
        }
        var builder = builders.FirstOrDefault(b => b.DocumentType == type)
            ?? throw new DomainValidationException("docType", "This document type is not printable yet.");
        var set = await permissions.GetCurrentAsync(ct);
        // 403 up front when the permission is held nowhere; the branch check follows once the document is found.
        if (!ViewPermissions[type].Any(code => set.PermittedBranches(code) is not { Count: 0 }))
        {
            throw new PrintForbiddenException("You do not have permission to print this document.");
        }
        return (builder, set);
    }

    private async Task<PrintDocumentHead?> FindAuthorisedAsync(IPrintDocumentBuilder builder, EffectivePermissionSet set, PrintDocumentType type, Guid documentId, CancellationToken ct)
    {
        var head = await builder.FindHeadAsync(documentId, ct); // existing branch query filters: outside the caller's branches = null = 404
        if (head is null) return null;

        // Shipments also follow the read API's source-location visibility (FI-D32, ShipmentsController.Get): a hidden source is a 404.
        if (type == PrintDocumentType.Shipment && access is not null && !await access.CanViewAsync(type, documentId, ct)) return null;

        // PD-D43: consignments and send-backs are location-scoped, not branch-filtered; the API's visibility rules decide, and hidden is a 404 (no existence leak).
        if (type is PrintDocumentType.Consignment or PrintDocumentType.SendBack)
        {
            return access is not null && await access.CanViewAsync(type, documentId, ct) ? head : null;
        }

        var codes = ViewPermissions[type];
        // A company-level document (a shipment with no source branch) is for company-wide permission holders only; anyone else sees nothing, like the read API.
        if (head.CompanyLevelOnly) return codes.Any(code => set.PermittedBranches(code) is null) ? head : null;

        // A document with no branch (an expense tagged to none) is visible to every holder of the permission; PrepareAsync checked it is held somewhere.
        var branches = head.AccessBranches;
        if (branches.Count > 0 && !codes.Any(code => branches.Any(branch => set.HasAtBranch(code, branch))))
        {
            throw new PrintForbiddenException("You do not have permission to print documents of this branch.");
        }
        return head;
    }

    private static string SafeFileName(string number)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(number.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray()).Trim();
        return cleaned.Length == 0 ? "document" : cleaned;
    }
}

using Sellora.Domain.Abstractions;
using Sellora.Domain.Printing;

namespace Sellora.Domain.Entities;

/// <summary>Append-only audit row written when a print or PDF is requested (PD-D13, PD-D16). Never updated or deleted.</summary>
public class PrintLog : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid? BranchId { get; set; }
    public PrintDocumentType DocumentType { get; set; }
    /// <summary>Polymorphic reference to the printed document; deliberately no foreign key.</summary>
    public Guid DocumentId { get; set; }
    /// <summary>Snapshot of the document number at print time.</summary>
    public required string DocumentNumber { get; set; }
    public PrintFormat Format { get; set; }
    public PrintOutput Output { get; set; }
    /// <summary>1 = original, 2+ = reprints; unique per (company, document type, document).</summary>
    public int CopyNo { get; set; }
    public short Copies { get; set; }
    public DateTimeOffset PrintedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid PrintedByUserId { get; set; }
}

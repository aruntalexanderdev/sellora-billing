using Sellora.Domain.Abstractions;
using Sellora.Domain.Printing;

namespace Sellora.Domain.Entities;

/// <summary>Per-document-type defaults of one <see cref="PrintSettings"/> row (PD-D20). NULL = inherit.</summary>
public class PrintDocumentTypeSettings : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid PrintSettingsId { get; set; }
    public PrintSettings PrintSettings { get; set; } = null!;

    public PrintDocumentType DocumentType { get; set; }
    /// <summary>Validated against the allowed-format map in the service layer.</summary>
    public PrintFormat? DefaultFormat { get; set; }
    /// <summary>1-3 (CHECK).</summary>
    public short? Copies { get; set; }
    public bool? CopyLabelsEnabled { get; set; }
}

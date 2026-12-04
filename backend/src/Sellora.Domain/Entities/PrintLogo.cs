using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>A company logo stored as bytea (PD-D21: no blob storage exists). PNG or JPEG, at most 512 KB.</summary>
public class PrintLogo : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Content { get; set; }
    public int SizeBytes { get; set; }
    /// <summary>Lower-case hex SHA-256 of <see cref="Content"/>; used as the ETag.</summary>
    public required string Sha256 { get; set; }
    public DateTimeOffset UploadedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UploadedByUserId { get; set; }
}

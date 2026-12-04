using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;

namespace Sellora.Infrastructure.Data.Configurations;

internal static class PrintCheck
{
    /// <summary>"col" IN ('A', 'B', ...) from the enum names.</summary>
    public static string In<TEnum>(string column, bool nullable = false) where TEnum : struct, Enum
    {
        var list = string.Join(", ", Enum.GetNames<TEnum>().Select(n => $"'{n}'"));
        return nullable ? $"\"{column}\" IS NULL OR \"{column}\" IN ({list})" : $"\"{column}\" IN ({list})";
    }
}

public class PrintSettingsConfiguration : IEntityTypeConfiguration<PrintSettings>
{
    public void Configure(EntityTypeBuilder<PrintSettings> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.HeaderLines).HasMaxLength(500);
        builder.Property(p => p.FooterText).HasMaxLength(1000);
        builder.Property(p => p.TermsText).HasMaxLength(2000);
        builder.Property(p => p.SignatureLabel).HasMaxLength(100);
        builder.Property(p => p.BankAccountName).HasMaxLength(150);
        builder.Property(p => p.BankName).HasMaxLength(100);
        builder.Property(p => p.BankAccountNumber).HasMaxLength(40);
        builder.Property(p => p.BankIfsc).HasMaxLength(20);
        builder.Property(p => p.BankBranchName).HasMaxLength(100);

        // Two partial uniques instead of one over nullable BranchId (DocumentSequences precedent): one company row, one row per branch.
        builder.HasIndex(p => p.CompanyId, "IX_PrintSettings_CompanyId").IsUnique().HasFilter("\"BranchId\" IS NULL");
        builder.HasIndex(p => new { p.CompanyId, p.BranchId }, "IX_PrintSettings_CompanyId_BranchId").IsUnique().HasFilter("\"BranchId\" IS NOT NULL");

        builder.HasOne<Branch>().WithMany().HasForeignKey(p => new { p.CompanyId, p.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PrintSettings_Branches_CompanyId_BranchId");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(p => new { p.CompanyId, p.UpiFinancialAccountId })
            .HasPrincipalKey(a => new { a.CompanyId, a.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PrintSettings_FinancialAccounts_CompanyId_UpiFinancialAccountId");
        // Plain FK so SetNull cannot null CompanyId; same-company is checked by the service.
        builder.HasOne<PrintLogo>().WithMany().HasForeignKey(p => p.LogoId).IsRequired(false).OnDelete(DeleteBehavior.SetNull)
            .HasConstraintName("FK_PrintSettings_PrintLogos_LogoId");
        builder.HasIndex(p => p.LogoId, "IX_PrintSettings_LogoId");
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UpdatedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PrintSettings_Users_UpdatedByUserId");
        builder.HasIndex(p => p.UpdatedByUserId, "IX_PrintSettings_UpdatedByUserId");

        builder.ToTable(t => t.HasCheckConstraint("CK_PrintSettings_Id_NotEmpty", "\"Id\" <> '00000000-0000-0000-0000-000000000000'"));
    }
}

public class PrintDocumentTypeSettingsConfiguration : IEntityTypeConfiguration<PrintDocumentTypeSettings>
{
    public void Configure(EntityTypeBuilder<PrintDocumentTypeSettings> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.DocumentType).HasConversion<string>().HasMaxLength(30);
        builder.Property(p => p.DefaultFormat).HasConversion<string>().HasMaxLength(15);

        builder.HasOne(p => p.PrintSettings).WithMany(s => s.DocumentTypes).HasForeignKey(p => p.PrintSettingsId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("FK_PrintDocumentTypeSettings_PrintSettings_PrintSettingsId");
        builder.HasIndex(p => new { p.PrintSettingsId, p.DocumentType }, "IX_PrintDocumentTypeSettings_PrintSettingsId_DocumentType").IsUnique();

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PrintDocumentTypeSettings_DocumentType_Valid", PrintCheck.In<PrintDocumentType>("DocumentType"));
            t.HasCheckConstraint("CK_PrintDocumentTypeSettings_DefaultFormat_Valid", PrintCheck.In<PrintFormat>("DefaultFormat", nullable: true));
            t.HasCheckConstraint("CK_PrintDocumentTypeSettings_Copies_Range", "\"Copies\" IS NULL OR \"Copies\" BETWEEN 1 AND 3");
        });
    }
}

public class PrintLogoConfiguration : IEntityTypeConfiguration<PrintLogo>
{
    public void Configure(EntityTypeBuilder<PrintLogo> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ContentType).HasMaxLength(20).IsRequired();
        builder.Property(l => l.Content).HasColumnType("bytea").IsRequired();
        builder.Property(l => l.Sha256).HasMaxLength(64).IsRequired();

        builder.HasIndex(l => l.CompanyId, "IX_PrintLogos_CompanyId");
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.UploadedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PrintLogos_Users_UploadedByUserId");
        builder.HasIndex(l => l.UploadedByUserId, "IX_PrintLogos_UploadedByUserId");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PrintLogos_ContentType_Valid", "\"ContentType\" IN ('image/png', 'image/jpeg')");
            t.HasCheckConstraint("CK_PrintLogos_SizeBytes_Range", "\"SizeBytes\" BETWEEN 1 AND 524288");
        });
    }
}

public class PrintLogConfiguration : IEntityTypeConfiguration<PrintLog>
{
    public void Configure(EntityTypeBuilder<PrintLog> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.DocumentType).HasConversion<string>().HasMaxLength(30);
        builder.Property(l => l.DocumentNumber).HasMaxLength(60).IsRequired();
        builder.Property(l => l.Format).HasConversion<string>().HasMaxLength(15);
        builder.Property(l => l.Output).HasConversion<string>().HasMaxLength(10);

        builder.HasIndex(l => new { l.CompanyId, l.DocumentType, l.DocumentId, l.CopyNo }, "IX_PrintLogs_CompanyId_DocumentType_DocumentId_CopyNo").IsUnique();
        builder.HasIndex(l => new { l.CompanyId, l.PrintedAt }, "IX_PrintLogs_CompanyId_PrintedAt");

        builder.HasOne<Branch>().WithMany().HasForeignKey(l => new { l.CompanyId, l.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PrintLogs_Branches_CompanyId_BranchId");
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.PrintedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PrintLogs_Users_PrintedByUserId");
        builder.HasIndex(l => l.PrintedByUserId, "IX_PrintLogs_PrintedByUserId");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PrintLogs_DocumentType_Valid", PrintCheck.In<PrintDocumentType>("DocumentType"));
            t.HasCheckConstraint("CK_PrintLogs_Format_Valid", PrintCheck.In<PrintFormat>("Format"));
            t.HasCheckConstraint("CK_PrintLogs_Output_Valid", PrintCheck.In<PrintOutput>("Output"));
            t.HasCheckConstraint("CK_PrintLogs_CopyNo_Positive", "\"CopyNo\" >= 1");
            t.HasCheckConstraint("CK_PrintLogs_Copies_Positive", "\"Copies\" >= 1");
        });
    }
}

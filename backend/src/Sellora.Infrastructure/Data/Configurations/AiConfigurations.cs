using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

// AI assist (docs/features/ai-assist.md, Database design). Version = PostgreSQL xmin (repo's first optimistic-concurrency token).
// User ids are snapshots: deliberately no FKs (as PlatformAuditEvents.ActorUserId).
public class AiProviderConnectionConfiguration : IEntityTypeConfiguration<AiProviderConnection>
{
    public void Configure(EntityTypeBuilder<AiProviderConnection> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).HasMaxLength(100).IsRequired();
        builder.Property(c => c.ProviderType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(c => c.Capability).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.EndpointUrl).HasMaxLength(500);
        builder.Property(c => c.ModelName).HasMaxLength(100).IsRequired();
        builder.Property(c => c.ApiKeyProtected).HasMaxLength(4096);
        builder.Property(c => c.ApiKeyHint).HasMaxLength(8);
        builder.Property(c => c.TimeoutSeconds).HasDefaultValue(15);
        builder.Property(c => c.MaxConcurrentRequests).HasDefaultValue(4);
        builder.Property(c => c.IsEnabled).HasDefaultValue(false);
        builder.Property(c => c.IsDefault).HasDefaultValue(false);
        builder.Property(c => c.LastTestResult).HasMaxLength(20);
        builder.Property(c => c.LastError).HasMaxLength(500);
        builder.Property(c => c.Version).IsRowVersion();

        builder.HasIndex(c => c.Name, "IX_AiProviderConnections_Name").IsUnique();
        builder.HasIndex(c => new { c.Capability, c.IsEnabled }, "IX_AiProviderConnections_Capability_IsEnabled");
        // One enabled default per capability. A partial unique index cannot be deferred: the service clears the old default first.
        builder.HasIndex(c => c.Capability, "IX_AiProviderConnections_Default_Capability").IsUnique()
            .HasFilter("\"IsDefault\" AND \"IsEnabled\"");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_AiProviderConnections_Id_NotEmpty", "\"Id\" <> '00000000-0000-0000-0000-000000000000'");
            t.HasCheckConstraint("CK_AiProviderConnections_Name_NotEmpty", "btrim(\"Name\") <> ''");
            t.HasCheckConstraint("CK_AiProviderConnections_ProviderType", "\"ProviderType\" IN ('OpenAi', 'Anthropic', 'Gemini', 'AzureOpenAi', 'OpenAiCompatible')");
            t.HasCheckConstraint("CK_AiProviderConnections_Capability", "\"Capability\" IN ('Text', 'Speech')");
            t.HasCheckConstraint("CK_AiProviderConnections_EndpointUrl", "\"ProviderType\" NOT IN ('AzureOpenAi', 'OpenAiCompatible') OR (\"EndpointUrl\" IS NOT NULL AND btrim(\"EndpointUrl\") <> '')");
            t.HasCheckConstraint("CK_AiProviderConnections_TimeoutSeconds", "\"TimeoutSeconds\" BETWEEN 5 AND 60");
            t.HasCheckConstraint("CK_AiProviderConnections_MaxConcurrentRequests", "\"MaxConcurrentRequests\" BETWEEN 1 AND 50");
            t.HasCheckConstraint("CK_AiProviderConnections_Default_Enabled", "NOT \"IsDefault\" OR \"IsEnabled\"");
            t.HasCheckConstraint("CK_AiProviderConnections_LastTestResult", "\"LastTestResult\" IS NULL OR \"LastTestResult\" IN ('Success', 'Failed')");
        });
    }
}

// CompanyId -> Companies (Restrict) and the "Company" query filter come from SelloraDbContext.ConfigureCompanyOwnership/Filters.
public class CompanyAiSettingsConfiguration : IEntityTypeConfiguration<CompanyAiSettings>
{
    public void Configure(EntityTypeBuilder<CompanyAiSettings> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.IsEnabled).HasDefaultValue(false);
        builder.Property(s => s.VoiceMode).HasConversion<string>().HasMaxLength(20).IsRequired().HasDefaultValue(Sellora.Domain.Ai.AiVoiceMode.Off);
        builder.Property(s => s.ConsentNoticeVersion).HasMaxLength(20);
        builder.Property(s => s.Version).IsRowVersion();

        builder.HasIndex(s => s.CompanyId, "IX_CompanyAiSettings_CompanyId").IsUnique();

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_CompanyAiSettings_VoiceMode", "\"VoiceMode\" IN ('Off', 'Browser', 'Provider')");
            t.HasCheckConstraint("CK_CompanyAiSettings_MonthlyRequestCap", "\"MonthlyRequestCap\" IS NULL OR \"MonthlyRequestCap\" > 0");
            t.HasCheckConstraint("CK_CompanyAiSettings_MonthlyTokenCap", "\"MonthlyTokenCap\" IS NULL OR \"MonthlyTokenCap\" > 0");
            t.HasCheckConstraint("CK_CompanyAiSettings_Enabled_Stamp", "NOT \"IsEnabled\" OR (\"EnabledAt\" IS NOT NULL AND \"EnabledByUserId\" IS NOT NULL)");
        });
    }
}

public class AiUsageCounterConfiguration : IEntityTypeConfiguration<AiUsageCounter>
{
    public void Configure(EntityTypeBuilder<AiUsageCounter> builder)
    {
        builder.HasKey(u => new { u.CompanyId, u.PeriodMonth });
        builder.Property(u => u.PeriodMonth).HasColumnType("date");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_AiUsageCounters_PeriodMonth_FirstDay", "EXTRACT(DAY FROM \"PeriodMonth\") = 1");
            t.HasCheckConstraint("CK_AiUsageCounters_Counts_NonNegative", "\"Requests\" >= 0 AND \"FailedRequests\" >= 0 AND \"InputTokens\" >= 0 AND \"OutputTokens\" >= 0");
            t.HasCheckConstraint("CK_AiUsageCounters_Failed_LE_Requests", "\"FailedRequests\" <= \"Requests\"");
        });
    }
}

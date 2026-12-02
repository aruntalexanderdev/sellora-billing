using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

// Notifications N4 (NT-D32). Global operational table: not company-owned, no "Company" query filter. The seed row is inserted by the migration.
public class MaintenanceJobRunConfiguration : IEntityTypeConfiguration<MaintenanceJobRun>
{
    public void Configure(EntityTypeBuilder<MaintenanceJobRun> builder)
    {
        builder.HasKey(j => j.JobName);
        builder.Property(j => j.JobName).HasMaxLength(100);
        builder.Property(j => j.LastStartedAt).HasColumnType("timestamp with time zone");
        builder.Property(j => j.LastCompletedAt).HasColumnType("timestamp with time zone");
        builder.Property(j => j.LastDeletedCount).HasDefaultValue(0);
        builder.Property(j => j.LastError).HasMaxLength(1000);
    }
}

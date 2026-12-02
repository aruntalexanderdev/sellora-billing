using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

public class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Channel).HasMaxLength(20).IsRequired();
        builder.Property(p => p.Endpoint).HasMaxLength(2000).IsRequired();
        builder.Property(p => p.P256dh).HasMaxLength(200);
        builder.Property(p => p.Auth).HasMaxLength(100);
        builder.Property(p => p.UserAgent).HasMaxLength(300);
        builder.Property(p => p.FailureCount).HasDefaultValue(0);

        builder.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(p => new { p.CompanyId, p.Endpoint }, "UX_PushSubscriptions_CompanyId_Endpoint").IsUnique();
        builder.HasIndex(p => new { p.CompanyId, p.UserId }, "IX_PushSubscriptions_CompanyId_UserId");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PushSubscriptions_Channel", "\"Channel\" IN ('WebPush')");
            t.HasCheckConstraint("CK_PushSubscriptions_WebPushKeys", "\"Channel\" <> 'WebPush' OR (\"P256dh\" IS NOT NULL AND \"Auth\" IS NOT NULL)");
        });
    }
}

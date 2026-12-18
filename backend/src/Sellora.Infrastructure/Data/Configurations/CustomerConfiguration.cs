using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

public class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).HasMaxLength(150).IsRequired();
        builder.Property(c => c.Phone).HasMaxLength(20);
        builder.Property(c => c.Address).HasMaxLength(250);
        builder.Property(c => c.Gstin).HasMaxLength(15); // PD-D28: length only; format is validated by the service
        builder.HasAlternateKey(c => new { c.CompanyId, c.Id });
        builder.HasIndex(c => c.Name);

        // R3b: default price level; the shared walk-in record is always Retail.
        builder.Property(c => c.DefaultPriceLevel).HasConversion<string>().HasMaxLength(16).HasDefaultValue(PriceLevel.Retail);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Customers_DefaultPriceLevel_Valid", PrintCheck.In<PriceLevel>("DefaultPriceLevel"));
            t.HasCheckConstraint("CK_Customers_WalkIn_Retail", "NOT \"IsWalkIn\" OR \"DefaultPriceLevel\" = 'Retail'");
        });

        GeoLinkConfiguration.Apply(builder, "Customers");
    }
}

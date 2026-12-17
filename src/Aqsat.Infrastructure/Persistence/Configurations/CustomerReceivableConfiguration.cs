using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class CustomerReceivableConfiguration : AqsatEntityConfiguration<CustomerReceivable>
{
    public override void Configure(EntityTypeBuilder<CustomerReceivable> builder)
    {
        base.Configure(builder);

        builder.Property(r => r.Amount).HasPrecision(18, 0);
        builder.Property(r => r.PaidAmount).HasPrecision(18, 0);
        builder.Property(r => r.Status).HasConversion<byte>().IsRequired();

        builder.HasOne(r => r.Customer).WithMany().HasForeignKey(r => r.CustomerId);
        builder.HasOne(r => r.Policy).WithMany().HasForeignKey(r => r.PolicyId);

        builder.HasIndex(r => new { r.AgencyId, r.CustomerId });
        builder.HasIndex(r => new { r.AgencyId, r.PolicyId });
        builder.HasIndex(r => new { r.AgencyId, r.Status });
    }
}

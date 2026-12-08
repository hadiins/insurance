using Aqsat.Domain;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class VatRateConfiguration : AqsatEntityConfiguration<VatRate>
{
    public override void Configure(EntityTypeBuilder<VatRate> builder)
    {
        base.Configure(builder);

        builder.Property(r => r.RatePercent).HasPrecision(9, 4);

        // One open (EffectiveTo == null) row per agency is the invariant the endpoint maintains by
        // closing the previous row before inserting; the index below keeps the lookup cheap.
        builder.HasIndex(r => new { r.AgencyId, r.EffectiveFrom });
    }
}

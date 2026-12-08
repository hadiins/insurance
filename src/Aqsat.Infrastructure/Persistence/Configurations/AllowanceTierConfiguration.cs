using Aqsat.Domain;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class AllowanceTierConfiguration : AqsatEntityConfiguration<AllowanceTier>
{
    public override void Configure(EntityTypeBuilder<AllowanceTier> builder)
    {
        base.Configure(builder);

        builder.Property(t => t.Percent).HasPrecision(9, 4);

        // The reports look a version up per installment by (deadline → greatest EffectiveFrom),
        // and the ladder itself is read ordered by version and rung; this index serves both.
        builder.HasIndex(t => new { t.AgencyId, t.EffectiveFrom, t.MinDaysOverdue });
    }
}

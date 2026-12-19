using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class PlatformBaleSettingsConfiguration : AqsatEntityConfiguration<PlatformBaleSettings>
{
    public override void Configure(EntityTypeBuilder<PlatformBaleSettings> builder)
    {
        base.Configure(builder);

        builder.Property(s => s.ApiPublicBaseUrl).HasMaxLength(500);

        // Singleton-by-convention — same rationale as ApiIrSettingsConfiguration: the panel's
        // GET/PUT is the only writer and reads-before-write, so two rows cannot arise from
        // ordinary use. No unique index — there is no natural key to constrain.
    }
}

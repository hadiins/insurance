using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class OccupationConfiguration : AqsatEntityConfiguration<Occupation>
{
    public override void Configure(EntityTypeBuilder<Occupation> builder)
    {
        base.Configure(builder);

        builder.Property(o => o.Title).HasMaxLength(200).IsRequired();

        builder.HasIndex(o => o.Title).IsUnique();
    }
}

using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class BaleWebhookTokenIndexConfiguration : AqsatEntityConfiguration<BaleWebhookTokenIndex>
{
    public override void Configure(EntityTypeBuilder<BaleWebhookTokenIndex> builder)
    {
        base.Configure(builder);

        builder.Property(t => t.Token).HasMaxLength(43).IsRequired();

        // One token resolves to one agency — RLS-exempt by design, same reasoning as
        // PortalInvitationTokenIndexConfiguration. One row per agency, so AgencyId is unique too.
        builder.HasIndex(t => t.Token).IsUnique();
        builder.HasIndex(t => t.AgencyId).IsUnique();
    }
}

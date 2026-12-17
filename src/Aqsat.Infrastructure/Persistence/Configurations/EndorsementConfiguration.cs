using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class EndorsementConfiguration : AqsatEntityConfiguration<Endorsement>
{
    public override void Configure(EntityTypeBuilder<Endorsement> builder)
    {
        base.Configure(builder);

        builder.Property(e => e.EndorsementNo).HasMaxLength(40).IsRequired();
        builder.Property(e => e.Type).HasMaxLength(60).IsRequired();
        builder.Property(e => e.PremiumDelta).HasPrecision(18, 0);
        builder.Property(e => e.ServiceFeeDelta).HasPrecision(18, 0);
        builder.Property(e => e.LeviesDelta).HasPrecision(18, 0);
        builder.Property(e => e.CollectibleAmount).HasPrecision(18, 0);
        builder.Property(e => e.RefundAmount).HasPrecision(18, 0);
        builder.Property(e => e.Description).HasMaxLength(500);
        builder.Property(e => e.RefundPaidOn);
        builder.Property(e => e.ReversedAt);

        builder.HasOne(e => e.Policy).WithMany().HasForeignKey(e => e.PolicyId);

        builder.HasIndex(e => new { e.AgencyId, e.PolicyId });

        // An endorsement number is the document's identity: two rows sharing it make the paper
        // trail ambiguous. Not filtered, like the policy-number index — a soft-deleted endorsement
        // keeps its number consumed forever.
        builder.HasIndex(e => new { e.AgencyId, e.EndorsementNo }).IsUnique();
    }
}

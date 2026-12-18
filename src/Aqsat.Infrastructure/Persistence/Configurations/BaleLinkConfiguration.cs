using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class BaleLinkConfiguration : AqsatEntityConfiguration<BaleLink>
{
    public override void Configure(EntityTypeBuilder<BaleLink> builder)
    {
        base.Configure(builder);

        builder.Property(l => l.Mobile).HasMaxLength(15).IsRequired();

        builder.HasOne(l => l.Customer).WithMany().HasForeignKey(l => l.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(l => l.Marketer).WithMany().HasForeignKey(l => l.MarketerId).OnDelete(DeleteBehavior.Restrict);

        // One active chat links to at most one person at a time; a revoked link (IsActive = 0)
        // frees the chat id to be linked again (e.g. a different family member borrows the phone).
        builder.HasIndex(l => new { l.AgencyId, l.ChatId })
            .IsUnique()
            .HasFilter("[IsDeleted] = 0 AND [IsActive] = 1");
        // Rule 5: every FK gets its own index, AgencyId first (rule 3).
        builder.HasIndex(l => new { l.AgencyId, l.CustomerId });
        builder.HasIndex(l => new { l.AgencyId, l.MarketerId });
    }
}

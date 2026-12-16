using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class ReminderLogConfiguration : AqsatEntityConfiguration<ReminderLog>
{
    public override void Configure(EntityTypeBuilder<ReminderLog> builder)
    {
        base.Configure(builder);

        // This table grows by tens of millions of rows a month at platform scale (60k agencies x
        // ~960 installments due/month x up to 3 offsets). Its key includes SentAt so the table can
        // be partitioned by month later without an offline PK/clustered rebuild.
        builder.HasKey(r => new { r.Id, r.SentAt }).IsClustered(false);
        builder.HasIndex(r => r.BizId).IsUnique().IsClustered(false);
        builder.HasIndex(r => new { r.SentAt, r.BizId }).IsUnique().IsClustered();

        builder.Property(r => r.Mobile).HasMaxLength(15).IsRequired();
        builder.Property(r => r.TemplateKey).HasMaxLength(60).IsRequired();
        builder.Property(r => r.ProviderMessageId).HasMaxLength(100);

        builder.HasOne(r => r.Installment).WithMany().HasForeignKey(r => r.InstallmentId);
        builder.HasOne(r => r.RenewalWatch).WithMany().HasForeignKey(r => r.RenewalWatchId);
        builder.HasOne(r => r.Policy).WithMany().HasForeignKey(r => r.PolicyId);
        builder.HasOne(r => r.Marketer).WithMany().HasForeignKey(r => r.MarketerId);

        // The idempotency key rule 25 depends on: "if already sent (installmentId, offset): skip".
        builder.HasIndex(r => new { r.AgencyId, r.InstallmentId, r.OffsetDays, r.RecipientType })
            .IsUnique()
            .HasFilter("[InstallmentId] IS NOT NULL AND [IsDeleted] = 0");
        builder.HasIndex(r => new { r.AgencyId, r.RenewalWatchId, r.OffsetDays, r.RecipientType })
            .IsUnique()
            .HasFilter("[RenewalWatchId] IS NOT NULL AND [IsDeleted] = 0");
        // Deferred down-payment reminders key on (policy, offset) the same way — a policy has one
        // promised DP, so (policy, offset) is the full dedupe key (rule 25 applied to DP).
        builder.HasIndex(r => new { r.AgencyId, r.PolicyId, r.OffsetDays, r.RecipientType })
            .IsUnique()
            .HasFilter("[PolicyId] IS NOT NULL AND [InstallmentId] IS NULL AND [IsDeleted] = 0");
        // Marketer digest: at most one per marketer per Iran day.
        builder.HasIndex(r => new { r.AgencyId, r.MarketerId, r.DigestDate })
            .IsUnique()
            .HasFilter("[MarketerId] IS NOT NULL AND [IsDeleted] = 0");

        // Today's SMS counters and per-day cost reports read by SentAt.
        builder.HasIndex(r => new { r.AgencyId, r.SentAt });
    }

    protected override bool IncludeAgencyIdIndex => false;
}

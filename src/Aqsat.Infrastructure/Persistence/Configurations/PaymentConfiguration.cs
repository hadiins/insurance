using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

public sealed class PaymentConfiguration : AqsatEntityConfiguration<Payment>
{
    public override void Configure(EntityTypeBuilder<Payment> builder)
    {
        base.Configure(builder);

        builder.Property(p => p.Amount).HasPrecision(18, 0);
        builder.Property(p => p.Method).HasMaxLength(30).IsRequired();
        builder.Property(p => p.ReferenceNo).HasMaxLength(60);
        builder.Property(p => p.Note).HasMaxLength(300);

        builder.HasOne(p => p.Customer).WithMany().HasForeignKey(p => p.CustomerId);

        builder.HasOne(p => p.Endorsement).WithMany().HasForeignKey(p => p.EndorsementId);
        builder.HasOne(p => p.CustomerReceivable).WithMany().HasForeignKey(p => p.CustomerReceivableId);

        builder.HasOne(p => p.CashBox).WithMany().HasForeignKey(p => p.CashBoxId);
        builder.HasOne(p => p.BankAccount).WithMany().HasForeignKey(p => p.BankAccountId);

        builder.HasIndex(p => new { p.AgencyId, p.CustomerId });
        builder.HasIndex(p => new { p.AgencyId, p.CashBoxId });
        builder.HasIndex(p => new { p.AgencyId, p.BankAccountId });

        // The endorsement receivable cap sums receipts by EndorsementId on every attempt; without
        // this index that sum scans the agency's whole payment history.
        builder.HasIndex(p => new { p.AgencyId, p.EndorsementId });

        // Same thought for customer-receivable receipts: the remainings are summed by
        // CustomerReceivableId whenever the file or a receipt attempt loads the claim.
        builder.HasIndex(p => new { p.AgencyId, p.CustomerReceivableId });

        // Reports and receipts filter by PaidOn within an agency (P&L, cash flow).
        builder.HasIndex(p => new { p.AgencyId, p.PaidOn });

        // Idempotency (CLAUDE.md rule 24) is keyed on the client's submission id, not on the
        // amount. A unique index on (InstallmentIdHint, PaidOn, Amount) made two legitimate
        // 500,000-toman cash receipts on the same day collide, and the duplicate-key handler
        // treated the second as a success and discarded it.
        builder.HasIndex(p => new { p.AgencyId, p.ClientRequestId })
            .IsUnique()
            .HasFilter("[ClientRequestId] IS NOT NULL AND [IsDeleted] = 0");

        // Supports the legacy fallback lookup when a client sends no idempotency key.
        builder.HasIndex(p => new { p.AgencyId, p.InstallmentIdHint, p.PaidOn });
    }

    protected override bool IncludeAgencyIdIndex => false;
}

using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

/// <summary>
/// Append-only credit ledger. Uses the shared Entity Id/BizId pattern (sequential-GUID
/// non-clustered PK + IDENTITY clustered BizId) via the central configuration, but is keyed for reads
/// on OrganizationId — like the balance, NOT AgencyId, so it stays outside RLS (the owner grants
/// across every agency; an agency reads only its own rows).
///
/// MUST extend AqsatEntityConfiguration&lt;T&gt; like every other Entity-derived configuration: that
/// base is what maps the inherited SoftDeletableEntity.RowVersion to a store-generated SQL Server
/// `rowversion` (and Id to NEWSEQUENTIALID(), BizId to IDENTITY). Implementing
/// IEntityTypeConfiguration directly — as an earlier draft did — silently produces
/// `varbinary(max) NOT NULL` / non-identity columns, so every INSERT fails with "Cannot insert the
/// value NULL into column 'RowVersion'" (caught by AgencyCreditServiceTests before release).</summary>
public sealed class AgencyCreditTransactionConfiguration : AqsatEntityConfiguration<AgencyCreditTransaction>
{
    public override void Configure(EntityTypeBuilder<AgencyCreditTransaction> builder)
    {
        base.Configure(builder);

        // Reads are always "this agency's history, newest first" (history endpoint) or the newest
        // grant (the header chip's last-grant quantity) — both lead with OrganizationId (rule 3).
        builder.HasIndex(t => new { t.OrganizationId, t.BizId });

        builder.Property(t => t.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.Note).HasMaxLength(500);
    }
}

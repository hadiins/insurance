using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

/// <summary>
/// Immutable append-only — bigint identity PK (not the Entity Id/BizId pattern; this table is
/// huge). No RowVersion, no soft delete: audit rows are never updated after insert.
/// </summary>
public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        // The key and clustered index include OccurredAt so this table is partition-ready by
        // month. SQL Server requires the partitioning column in every unique index; adding it
        // later on a billion-row audit table is an offline rebuild, so it is decided here.
        builder.HasKey(a => new { a.Id, a.OccurredAt }).IsClustered(false);
        builder.Property(a => a.Id).UseIdentityColumn();
        builder.HasIndex(a => new { a.OccurredAt, a.Id }).IsUnique().IsClustered();

        builder.Property(a => a.UserDisplayName).HasMaxLength(120).IsRequired();
        builder.Property(a => a.EntityType).HasMaxLength(60).IsRequired();
        builder.Property(a => a.Description).HasMaxLength(400).IsRequired();
        builder.Property(a => a.IpAddress).HasMaxLength(45);

        // CLAUDE.md rule 3 (AgencyId first) takes precedence over docs/PHASE-1-SPEC.md's example
        // (PolicyId, OccurredAt DESC) — see plan notes.
        builder.HasIndex(a => new { a.AgencyId, a.PolicyId, a.OccurredAt })
            .IsDescending(false, false, true);

        // The agency-wide activity feed (no policy filter) had no index of its own.
        builder.HasIndex(a => new { a.AgencyId, a.OccurredAt })
            .IsDescending(false, true);
    }
}

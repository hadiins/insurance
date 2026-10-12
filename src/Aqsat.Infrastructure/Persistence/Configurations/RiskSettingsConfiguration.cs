using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

/// <summary>1:1 extension of Organization keyed directly on OrganizationId — OrgSettings pattern.</summary>
public sealed class RiskSettingsConfiguration : IEntityTypeConfiguration<RiskSettings>
{
    public void Configure(EntityTypeBuilder<RiskSettings> builder)
    {
        builder.HasKey(s => s.OrganizationId);

        builder.Property(s => s.RowVersion).IsRowVersion();

        // Existing agencies must keep the Phase 2B default (PD on) when the migration adds the
        // column: without an explicit true default the SQL column would be created as 0 (CLR
        // default) and every pre-existing row would silently opt out of ML.
        builder.Property(s => s.MlPdEnabled).HasDefaultValue(true);

        builder.HasOne(s => s.Organization)
            .WithOne()
            .HasForeignKey<RiskSettings>(s => s.OrganizationId);
    }
}

using Aqsat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Aqsat.Infrastructure.Persistence.Configurations;

/// <summary>1:1 extension of Organization keyed directly on OrganizationId — OrgSettings/RiskSettings
/// pattern. Deliberately not AgencyId-keyed: the owner grants credits to any agency (a cross-agency
/// write) and the agency reads only its own row, so it stays outside the RLS security policy.</summary>
public sealed class AgencyCreditBalanceConfiguration : IEntityTypeConfiguration<AgencyCreditBalance>
{
    public void Configure(EntityTypeBuilder<AgencyCreditBalance> builder)
    {
        builder.HasKey(b => b.OrganizationId);
        builder.Property(b => b.RowVersion).IsRowVersion();

        builder.HasOne(b => b.Organization)
            .WithOne()
            .HasForeignKey<AgencyCreditBalance>(b => b.OrganizationId);
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <summary>Closes an RLS coverage gap the RlsCoverageTests caught: BaleLinks carries AgencyId
    /// and real per-agency tenant data (which chat is linked to which customer/marketer), but was
    /// never added to dbo.AgencyAccessPolicy when the بله integration shipped — a cross-tenant leak.
    /// BaleWebhookTokenIndex, the other table the test flagged, stays deliberately exempt (same
    /// reasoning as PortalInvitationTokenIndex) and is not touched here.</summary>
    public partial class AddBaleLinksRlsPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "ADD FILTER PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.BaleLinks, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.BaleLinks AFTER INSERT, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.BaleLinks AFTER UPDATE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "DROP FILTER PREDICATE ON dbo.BaleLinks, " +
                "DROP BLOCK PREDICATE ON dbo.BaleLinks AFTER INSERT, " +
                "DROP BLOCK PREDICATE ON dbo.BaleLinks AFTER UPDATE;");
        }
    }
}

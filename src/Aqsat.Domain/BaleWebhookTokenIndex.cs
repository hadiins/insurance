using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>
/// RLS-exempt token→agency lookup for the بله webhook URL — same shape and purpose as
/// PortalInvitationTokenIndex/PaymentLinkTokenIndex: the one read an unauthenticated POST from
/// Bale's own servers gets before any RLS-scoped work begins. One row per agency (replaced whenever
/// the agency enables Bale or rotates the token); AgencyId is duplicated here on purpose so
/// resolving it never requires a join back into OrgSettings under a NULL session context.
/// </summary>
public class BaleWebhookTokenIndex : Entity
{
    public string Token { get; set; } = default!;
    public Guid AgencyId { get; set; }
}

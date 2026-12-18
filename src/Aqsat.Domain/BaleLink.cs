using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>
/// Links one بله chat to one Customer or Marketer, created only after the person proves ownership
/// of their registered mobile by sharing their بله contact — Contact.phone_number comes from
/// Bale's own server when the user taps the request_contact button, so it cannot be spoofed by
/// anything the chat itself sends (owner decision 2026-12-17: this replaces an OTP second factor).
/// From here on, reminders and balance replies for that person may go through Bale instead of SMS.
/// </summary>
public class BaleLink : AgencyOwnedEntity
{
    public long ChatId { get; set; }
    public long? BaleUserId { get; set; }

    /// <summary>The Contact.phone_number بله returned, normalized the same way as Customer.Mobile.
    /// Kept for forensics even though the match already happened at link time.</summary>
    public string Mobile { get; set; } = default!;

    /// <summary>Exactly one of CustomerId/MarketerId is set — enforced by BaleWebhookService at the
    /// single call site that creates a link, not by a database CHECK.</summary>
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    public Guid? MarketerId { get; set; }
    public Marketer? Marketer { get; set; }

    public DateTimeOffset LinkedAtUtc { get; set; }

    /// <summary>The agency can revoke a chat's access without losing the row (audit trail stays).
    /// A revoked chat id can be re-linked (e.g. a different family member borrows the same phone).</summary>
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? RevokedAtUtc { get; set; }
}

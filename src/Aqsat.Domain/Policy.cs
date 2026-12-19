using System.ComponentModel.DataAnnotations.Schema;
using Aqsat.Domain.Common;
using Aqsat.Domain.Enums;

namespace Aqsat.Domain;

public class Policy : AgencyOwnedEntity, IAuditableEntity
{
    public string PolicyNumber { get; set; } = default!;

    public Guid InsuranceLineId { get; set; }
    public InsuranceLine InsuranceLine { get; set; } = default!;

    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = default!;

    /// <summary>Only for lines where InsuranceLine.RequiresVehicle — never force this onto every
    /// policy (CLAUDE.md "Multi-line from day one").</summary>
    public Guid? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    /// <summary>Only for lines where InsuranceLine.RequiresProperty (آتش‌سوزی and similar).</summary>
    public Guid? PropertySubjectId { get; set; }
    public PropertySubject? PropertySubject { get; set; }

    /// <summary>Raw, as imported — resolved against ContractTemplate to determine IsInstallment.</summary>
    public string ContractName { get; set; } = default!;

    public bool IsInstallment { get; set; }

    /// <summary>This policy was issued through the wizard's installment flow, so its down payment
    /// is hard-blocked (server-side) until the portal verification chain completes — fee payment,
    /// credit inquiries, agency approval and customer contract approval (owner decision
    /// 2026-09-01, «انسداد کامل»). False for cash issuance and for imported policies, whose down
    /// payments never had this gate. Also false for installment policies created while the owner's
    /// VerificationEnabled switch is off (see VerificationBypassedByOwner below).</summary>
    public bool RequiresVerification { get; set; }

    /// <summary>Stamped at creation when an installment policy skips verification because the
    /// platform owner's VerificationEnabled switch is off (pending PSP license). Audit marker only:
    /// no gate reads this flag — the live switch plus RequiresVerification=false already encode the
    /// decision. Lets a later audit tell "issued without verification by owner decision" apart from
    /// "cash/imported, never in the chain's scope".</summary>
    public bool VerificationBypassedByOwner { get; set; }

    /// <summary>Stamped at creation when an installment policy skips verification because it is
    /// HISTORICAL — both its IssueDate and StartDate predate the agency's owner-set
    /// VerificationStartDate (owner decision 2026-10-13). Audit marker only, same contract as
    /// VerificationBypassedByOwner: no gate reads it; RequiresVerification=false already encodes the
    /// decision. Lets an audit (and the owner's monthly "how many historical policies" report) tell
    /// "backfilled pre-onboarding policy, deliberately outside the chain" apart from
    /// "owner switch off" and from "cash/imported, never in scope".</summary>
    public bool VerificationSkippedHistorical { get; set; }

    public DateOnly IssueDate { get; set; }

    /// <summary>Drives every due date: DueDate(n) = StartDate + n months, same day-of-month.</summary>
    public DateOnly StartDate { get; set; }

    public DateOnly EndDate { get; set; }

    // Money, in TOMAN, in this exact order — the order itself is a business rule
    // (docs/PHASE-1-SPEC.md §2.5/§5): premium -> service fee -> down payment -> installments.

    /// <summary>حق بیمه — the commission base. Never TotalReceivable.</summary>
    public decimal NetPremium { get; set; }

    /// <summary>کارمزد خدمات — the agency's own fee, added after the premium, never part of the
    /// marketer commission base.</summary>
    public decimal ServiceFee { get; set; }

    /// <summary>عوارض قانونی حق بیمه — the statutory levies the premium carries (the funds the
    /// insurer collects on the government's behalf, e.g. صندوق خسارت‌های بدنی). Part of what the
    /// customer owes and part of what the agency remits to the insurer, but NEVER the commission
    /// base: that money is not the agency's to earn a percentage on, and paying marketer commission
    /// on it overpays every marketer on every imported policy whose source file only prints
    /// «حق بیمه با عوارض». Kept as its own column instead of folding it into NetPremium so the
    /// two questions (how much does the customer owe / what may commission accrue on) get separate
    /// answers. Zero when the source does not state the levies separately — the additive default
    /// leaves every existing row's numbers untouched.</summary>
    public decimal Levies { get; set; }

    /// <summary>مالیات بر ارزش افزوده on ServiceFee — locked at issuance from the dated VatRate
    /// effective on IssueDate. Collected from the customer and remitted to the state through
    /// سامانه مؤدیان; never income, never levy, never commission base. Zero when the agency has
    /// not configured a rate, so nothing changes for existing policies.</summary>
    public decimal VatAmount { get; set; }

    /// <summary>= NetPremium + Levies + ServiceFee + VatAmount. What the customer owes;
    /// installments divide this. Levies and VAT belong on the customer's bill even though neither
    /// reaches the commission base.</summary>
    [NotMapped]
    public decimal TotalReceivable => NetPremium + Levies + ServiceFee + VatAmount;

    /// <summary>A free amount the agent picks, not a percentage — never enforce a ratio.</summary>
    public decimal DownPayment { get; set; }

    /// <summary>When the down payment is promised to be collected (deferred collection) —
    /// set by the agent at schedule-time when choosing to collect the DP later rather than today.
    /// When set, the policy can be finalized even if the DP is not yet received, and this date
    /// surfaces in the worklist so the agency follows up.</summary>
    public DateOnly? DownPaymentDueDate { get; set; }

    /// <summary>= TotalReceivable - DownPayment.</summary>
    [NotMapped]
    public decimal FinancedAmount => TotalReceivable - DownPayment;

    public int InstallmentCount { get; set; }

    /// <summary>What the insurer pays the agency — for the P&L report, not the customer's balance.</summary>
    public decimal? AgencyCommissionPercent { get; set; }
    public decimal? AgencyCommissionAmount { get; set; }

    /// <summary>Locked at issuance — a later MarketerRate change never alters this policy's
    /// CommissionEntry rows.</summary>
    public Guid? MarketerId { get; set; }
    public Marketer? Marketer { get; set; }
    public decimal? MarketerRatePercent { get; set; }

    public string? PreviousInsurer { get; set; }
    public bool IsRenewal { get; set; }

    /// <summary>Free text like Organization.InsurerName / RenewalWatch.CurrentInsurer (no Insurer
    /// entity exists) — the insurer this policy was actually issued with. Multi-insurer agencies
    /// need it to split the pending-remittance liability per insurer. Null on existing/imported
    /// policies: consumers fall back to the agency's own Organization.InsurerName.</summary>
    public string? InsurerName { get; set; }

    public PolicyStatus Status { get; set; } = PolicyStatus.Active;

    /// <summary>Set by the cancel endpoint only. Verification rejection also cancels a policy but
    /// leaves these null, which is exactly how reopen tells an operator-initiated cancellation
    /// (reversible) from a terminal credit rejection.</summary>
    public DateTimeOffset? CancelledAt { get; set; }

    public string? CancellationReason { get; set; }

    /// <summary>The status to restore on reopen — Active or PendingConfirmation, captured at
    /// cancellation time so an unattended policy returns to the same worklist.</summary>
    public PolicyStatus? StatusBeforeCancellation { get; set; }

    public Guid? ImportBatchId { get; set; }
    public ImportBatch? ImportBatch { get; set; }

    // docs/TASK-24-POLICY-NUMBER.md §4.4 — derived parts of PolicyNumber, for search/reporting
    // only. PolicyNumber itself stays the source of truth and is never rewritten from these.
    public string? PnLineCode { get; set; }
    public string? PnAgencyCode { get; set; }
    public int? PnYear { get; set; }

    /// <summary>String, deliberately — a leading zero ("000248") must never round-trip through
    /// int and come back as "248", or the number stops matching Fanavaran's.</summary>
    public string? PnSerial { get; set; }

    public bool PnIsParsed { get; set; }
    public string? PnParseNote { get; set; }

    /// <summary>Entered via the "manual full number" escape hatch rather than composed from the
    /// locked line/agency/year parts — logged, per §2.</summary>
    public bool PnManualEntry { get; set; }

    /// <summary>Set only by the policy-number correction path, for the one save that carries it;
    /// it rides into the audit description so the reason survives without a column nobody reads.
    /// Never persisted — the audit row is the record.</summary>
    [NotMapped]
    public string? CorrectionReason { get; set; }

    /// <summary>Set only by the premium correction path (اصلاح مبلغ پیش از زمان‌بندی), same
    /// NotMapped contract as CorrectionReason: the reason rides into the audit row and is never
    /// persisted on this entity.</summary>
    [NotMapped]
    public string? MoneyCorrectionReason { get; set; }

    /// <summary>Only for the one save that cancels/reopens, same NotMapped contract as
    /// CorrectionReason: it rides into the audit description and is never persisted on its own.</summary>
    [NotMapped]
    public string? StatusChangeReason { get; set; }

    /// <summary>"cancel" or "reopen" for the save that carries <see cref="StatusChangeReason"/>.</summary>
    [NotMapped]
    public string? StatusChangeAction { get; set; }

    /// <summary>Full pre-built history sentence for data-correction saves (policy info or
    /// customer contact), same NotMapped contract as the other reasons: it rides into the audit
    /// row and is never persisted on the policy.</summary>
    [NotMapped]
    public string? HistorySummary { get; set; }

    Guid IAuditableEntity.PolicyId => Id;

    string IAuditableEntity.DescribeChange(AuditAction action) => action switch
    {
        AuditAction.Created => $"ثبت بیمه‌نامهٔ {PolicyNumber}",
        AuditAction.Updated => StatusChangeAction switch
        {
            "cancel" => $"ابطال بیمه‌نامه {PolicyNumber} — دلیل: {StatusChangeReason}",
            "reopen" => $"برگشت از ابطال بیمه‌نامه {PolicyNumber} — دلیل: {StatusChangeReason}",
            _ => HistorySummary is { Length: > 0 } summary
                ? summary
                : MoneyCorrectionReason is { Length: > 0 } moneyReason
                    ? $"اصلاح مبلغ بیمه‌نامه {PolicyNumber} — دلیل: {moneyReason}"
                    : CorrectionReason is { Length: > 0 } reason
                        ? $"اصلاح شماره بیمه‌نامه {PolicyNumber} — دلیل: {reason}"
                        : $"ویرایش بیمه‌نامه {PolicyNumber}",
        },
        _ => $"تغییر بیمه‌نامهٔ {PolicyNumber}",
    };
}

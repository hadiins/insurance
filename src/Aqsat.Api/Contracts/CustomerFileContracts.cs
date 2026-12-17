namespace Aqsat.Api.Contracts;

public sealed record CustomerListItemDto(
    Guid Id, string FullName, string? Mobile, int PolicyCount, bool CanDelete = false,
    /// <summary>The editable halves of <see cref="FullName"/>, so the list's name dialog prefills
    /// the real parts instead of guessing a split.</summary>
    string? FirstName = null, string? LastName = null);

public sealed record CustomerFileDto(
    Guid CustomerId,
    string FullName,
    string? Mobile,
    string? NationalIdMasked,
    decimal AggregateBalance,
    IReadOnlyList<CustomerPolicySummaryDto> Policies,
    IReadOnlyList<CustomerPaymentDto> Payments,
    IReadOnlyList<CustomerCollateralDto> Collateral,
    IReadOnlyList<TimelineEntryDto> Timeline,
    /// <summary>مطالبات از مشتری — open debts created when a policy is cancelled (earned premium
    /// for the elapsed coverage minus what was actually collected).</summary>
    IReadOnlyList<CustomerReceivableDto> Receivables,
    /// <summary>Identity kind (owner decision 2026-09-21) — the file header shows the «اتباع»
    /// badge and the passport instead of a national ID for ForeignPassportOnly customers.</summary>
    Aqsat.Domain.Enums.CustomerKind Kind = Aqsat.Domain.Enums.CustomerKind.Iranian,
    string? PassportNumber = null,
    /// <summary>نام ضامن تاییدیه مشتری (در صورت ثبت شده در گام ۱ emissions) — قابل مشاهده در پرونده مشتری.</summary>
    string? GuarantorName = null,
    /// <summary>شماره همراه ضامن تاییدیه مشتری (در صورت ثبت شده در گام ۱ émissions) — قابل مشاهده در پرونده مشتری.</summary>
    string? GuarantorMobile = null,
    /// <summary>Every installment across every one of the customer's policies, due date included —
    /// the payment-history screen builds a real ledger (قسط due on a date / پرداخت on a date) from
    /// this plus <c>Payments</c>. Before this the screen could only show when money came in, never
    /// when it was due, so an agent could not tell an early payment from a missed one.</summary>
    IReadOnlyList<CustomerInstallmentDto>? Installments = null,
    /// <summary>The editable halves of <see cref="FullName"/> — the name dialog prefills from
    /// these instead of guessing a split.</summary>
    string? FirstName = null,
    string? LastName = null);

public sealed record CustomerPolicySummaryDto(
    Guid PolicyId, string PolicyNumber, string InsuranceLineNameFa, string Status, decimal TotalReceivable, decimal Balance);

public sealed record CustomerPaymentDto(
    Guid Id, decimal Amount, DateOnly PaidOn, string Method, string? ReferenceNo, IReadOnlyList<string> AllocatedTo);

public sealed record CustomerInstallmentDto(
    Guid Id, string PolicyNumber, string InsuranceLineNameFa, int SeqNo, DateOnly DueDate,
    decimal Amount, decimal PaidAmount, string Status, DateOnly? PaidOn = null);

public sealed record CustomerCollateralDto(
    Guid Id, string PolicyNumber, string Type, decimal Amount, DateOnly? DueDate, string Status);

/// <summary>مطالبه از مشتری — one debt tied to a cancelled policy. <see cref="PaidAmount"/> is what
/// has been received so far and <see cref="Remaining"/> what is still owed; a settled claim shows
/// PaidAmount == Amount and Remaining == 0.</summary>
public sealed record CustomerReceivableDto(
    Guid Id, string PolicyNumber, decimal Amount, decimal PaidAmount, decimal Remaining,
    DateOnly IssuedOn, DateOnly? SettledOn, string Status);

/// <summary>The standalone "ثبت پرداخت مستقل" flow — recording a payment without coming from the
/// countdown dashboard first. Only installments still owed (Unpaid/Partial) across every one of the
/// customer's policies, oldest due date first, matching the same allocation order Task 10's payment
/// recording already applies by default.</summary>
public sealed record OpenInstallmentDto(
    Guid InstallmentId, string PolicyNumber, string InsuranceLineNameFa, int SeqNo, DateOnly DueDate, decimal Balance, string Status);

/// <summary>مشتریان پرریسک — risk is read directly off existing data (overdue installments +
/// bounced cheques), never a separate score anyone has to maintain: currently-overdue installments
/// past their settlement deadline, and any cheque that has ever bounced.</summary>
public sealed record HighRiskCustomerDto(
    Guid CustomerId, string FullName, string? Mobile, int OverdueInstallmentCount, int MaxDaysOverdue, int BouncedChequeCount);

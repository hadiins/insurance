using System.ComponentModel.DataAnnotations;
using Aqsat.Domain.Enums;

namespace Aqsat.Api.Contracts;

/// <summary>دریافت وجه بابت تسویهٔ مطالبه از مشتری — the receipt that reduces a cancellation debt.
/// Method/cashbox fields mirror every other receipt endpoint; the claim's own balance is the cap.
/// Cheque is allowed (cash, bank transfer and cheque are the only operator methods an agency can
/// receive its own receivable with, unlike PosDirect which routes money to the insurer's account).</summary>
public sealed record SettleReceivableRequest(
    decimal Amount,
    DateOnly PaidOn,
    [MaxLength(30)] string Method,
    [MaxLength(60)] string? ReferenceNo = null,
    PaymentMethod? MethodType = null,
    Guid? CashBoxId = null,
    Guid? BankAccountId = null,
    ChequeDetailsRequest? Cheque = null,
    // Describes the receipt or the action taken on it, never the person paying (CLAUDE.md rule 8).
    [MaxLength(300)] string? Note = null,
    // Retries and double-clicks resend the same id; a new submission gets a new one.
    Guid? ClientRequestId = null);

/// <summary>After-the-fact numbers the settle form shows: what arrived now and what the claim still
/// owes afterward — no second round-trip needed.</summary>
public sealed record ReceivableSettlementResultDto(
    Guid PaymentId,
    Guid ReceivableId,
    decimal Amount,
    decimal PaidAmount,
    decimal Remaining,
    string Status);

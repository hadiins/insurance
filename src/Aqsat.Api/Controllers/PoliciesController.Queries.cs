using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Commission;
using Aqsat.Application.Common;
using Aqsat.Application.Endorsements;
using Aqsat.Application.Numbering;
using Aqsat.Application.Schedule;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Numbering;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Risk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aqsat.Api.Controllers;

/// <summary>Read-only policy endpoints: list, receipt status, policy file. Part of <see cref="PoliciesController"/>; routes, DI and attributes live on the main declaration.</summary>
public sealed partial class PoliciesController
{
    /// <summary>Backs فهرست بیمه‌نامه‌ها / بیمه‌نامه‌های اقساطی / باطل‌شده‌ها — one filtered list,
    /// same shape the CollateralPage payload pattern already established for one page serving
    /// several nav items.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<IReadOnlyList<PolicyListItemDto>>> List(
        [FromQuery] string? search, [FromQuery] string? status, [FromQuery] bool? isInstallment, CancellationToken ct)
    {
        var query = dbContext.Policies.AsNoTracking().Include(p => p.InsuranceLine).Include(p => p.Customer).AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var normalized = DigitNormalizer.ToLatin(term);

            // docs/TASK-24-POLICY-NUMBER.md §8 — four input shapes, OR'd together rather than
            // strictly disambiguated (a 4-digit term is genuinely ambiguous between a full "1405"
            // year and a "1110" line code per the doc's own table): full number substring match,
            // serial with-or-without leading zeros, year (3 or 4 digit), and line code.
            if (normalized.Length > 0 && normalized.All(char.IsAsciiDigit))
            {
                var paddedSerial = normalized.PadLeft(6, '0');
                int? candidateYear = normalized.Length switch
                {
                    3 => 1000 + int.Parse(normalized),
                    4 => int.Parse(normalized),
                    _ => null,
                };

                query = query.Where(p =>
                    p.PolicyNumber.Contains(term)
                    || p.Customer.FullName.Contains(term)
                    || p.PnSerial == normalized
                    || p.PnSerial == paddedSerial
                    || (candidateYear != null && p.PnYear == candidateYear)
                    || p.PnLineCode == normalized
                    || (p.Customer.Mobile != null && p.Customer.Mobile.Contains(normalized))
                    || (p.Customer.NationalId != null && p.Customer.NationalId.Contains(normalized))
                    || (p.Vehicle != null && p.Vehicle.PlateNormalized != null
                        && p.Vehicle.PlateNormalized.Contains(normalized)));
            }
            else
            {
                query = query.Where(p =>
                    p.PolicyNumber.Contains(term)
                    || p.Customer.FullName.Contains(term)
                    || (p.Customer.Mobile != null && p.Customer.Mobile.Contains(normalized))
                    || (p.Customer.NationalId != null && p.Customer.NationalId.Contains(normalized))
                    || (p.Vehicle != null && p.Vehicle.PlateNormalized != null
                        && p.Vehicle.PlateNormalized.Contains(normalized)));
            }
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PolicyStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            query = query.Where(p => p.Status == parsedStatus);
        }

        if (isInstallment is { } flag)
        {
            query = query.Where(p => p.IsInstallment == flag);
        }

        var policies = await query.OrderByDescending(p => p.IssueDate).Take(300).ToListAsync(ct);
        var policyIds = policies.Select(p => p.Id).ToList();

        var balanceByPolicy = await dbContext.Installments.AsNoTracking()
            .Where(i => policyIds.Contains(i.PolicyId))
            .GroupBy(i => i.PolicyId)
            .Select(g => new { PolicyId = g.Key, Balance = g.Sum(i => i.Amount - i.PaidAmount) })
            .ToDictionaryAsync(g => g.PolicyId, g => g.Balance, ct);

        var result = policies
            .Select(p => new PolicyListItemDto(
                p.Id, p.PolicyNumber, p.Customer.FullName, p.InsuranceLine.NameFa, p.Status.ToString(),
                p.IsInstallment, p.TotalReceivable, balanceByPolicy.GetValueOrDefault(p.Id), p.IssueDate))
            .ToList();

        return Ok(result);
    }

    private static bool IsEmptyVehicle(VehicleInput? vehicle) =>
        vehicle is null || (string.IsNullOrWhiteSpace(vehicle.Plate) && string.IsNullOrWhiteSpace(vehicle.Vin)
            && string.IsNullOrWhiteSpace(vehicle.Chassis) && string.IsNullOrWhiteSpace(vehicle.PlateTwoDigit));

    /// <summary>«ثبت دریافت» — everything a receipt-recording page needs about one policy in a
    /// single call: scheduled?, down payment already received?, which installments are still open,
    /// and (non-installment) whether the one full payment already landed.</summary>
    [HttpGet("{id:guid}/receipt-status")]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<PolicyReceiptStatusDto>> ReceiptStatus(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.AsNoTracking()
            .Include(p => p.Customer)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var isScheduled = policy.InstallmentCount > 0;

        var downPaymentReceived = policy.DownPayment > 0 && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod, ct);

        var openInstallments = await dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == policy.Id && i.Status != InstallmentStatus.Settled)
            .OrderBy(i => i.SeqNo)
            .Select(i => new OpenInstallmentRow(i.Id, i.SeqNo, i.DueDate, i.Amount, i.Balance, i.Status.ToString()))
            .ToListAsync(ct);

        // A non-installment policy's one "record-full-payment" receipt carries no Method sentinel —
        // any Payment hinting at this policy that isn't the down-payment marker is the full payment.
        var isFullyPaid = !policy.IsInstallment && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method != DownPaymentMethod
                && p.Method != WellKnownPaymentMethods.CancellationRefund
                && p.Method != WellKnownPaymentMethods.CancellationRefundReversal
                && !p.IsDeleted, ct);

        return Ok(new PolicyReceiptStatusDto(
            policy.Id, policy.PolicyNumber, policy.Customer.FullName, policy.IsInstallment, isScheduled,
            policy.TotalReceivable, policy.DownPayment, downPaymentReceived, openInstallments, isFullyPaid));
    }

    /// <summary>
    /// docs/TASKS.md Task 17 — the policy file: installments, endorsements, commission, and a
    /// history tab that is a single indexed query on AuditEntry.PolicyId (CLAUDE.md rule 28).
    /// </summary>
    [HttpGet("{id:guid}/file")]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<PolicyFileDto>> File(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.AsNoTracking()
            .Include(p => p.InsuranceLine)
            .Include(p => p.Customer)
            .Include(p => p.Marketer)
            .Include(p => p.Vehicle)
            .Include(p => p.PropertySubject!).ThenInclude(ps => ps.Occupation)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var installmentEntities = await dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);

        var installmentIds = installmentEntities.Select(i => i.Id).ToList();

        var latestPaymentDates = await dbContext.PaymentAllocations.AsNoTracking()
            .Where(pa => installmentIds.Contains(pa.InstallmentId) && pa.Payment != null && !pa.Payment.IsDeleted)
            .GroupBy(pa => pa.InstallmentId)
            .Select(g => new { InstallmentId = g.Key, LatestPaidOn = g.Max(pa => pa.Payment.PaidOn) })
            .ToDictionaryAsync(g => g.InstallmentId, g => g.LatestPaidOn, ct);

        var installments = installmentEntities
            .Select(i => new PolicyInstallmentDto(i.Id, i.SeqNo, i.DueDate, i.SettlementDeadline, i.Amount, i.PaidAmount, i.Balance, i.Status.ToString(), i.IsManuallyEdited,
                latestPaymentDates.TryGetValue(i.Id, out var paidOn) ? paidOn : (DateOnly?)null))
            .ToList();

        var endorsements = await dbContext.Endorsements.AsNoTracking()
            .Where(e => e.PolicyId == id)
            .OrderByDescending(e => e.IssueDate)
            .Select(e => new PolicyEndorsementDto(e.Id, e.EndorsementNo, e.Type, e.IssueDate, e.PremiumDelta, e.ServiceFeeDelta, e.LeviesDelta, e.Description))
            .ToListAsync(ct);

        var commissions = await dbContext.CommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == id)
            .Include(c => c.Installment)
            .OrderByDescending(c => c.EligibleAt)
            .Select(c => new PolicyCommissionRowDto(c.Id, c.Installment != null ? c.Installment.SeqNo : null, c.Amount, c.Status.ToString(), c.EligibleAt, c.PaidAt))
            .ToListAsync(ct);

        var timeline = await dbContext.AuditEntries.AsNoTracking()
            .Where(a => a.PolicyId == id)
            .OrderByDescending(a => a.OccurredAt)
            .Take(200)
            .Select(a => new TimelineEntryDto(a.UserDisplayName, a.OccurredAt, a.Description))
            .ToListAsync(ct);

        // Same single-source-of-truth received test as FinalizationReadinessErrorAsync (line ~534)
        // and TodayController.BuildDeferredDownPaymentsAsync — keep the three aligned.
        var downPaymentReceived = policy.DownPayment > 0 && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);

        // What the reopen dialog needs: the active cancellation endorsement's refund and the cash
        // fund it left, so the operator can confirm the customer returned the money.
        PolicyCancellationRefundDto? cancellationRefund = null;
        if (policy.Status == PolicyStatus.Cancelled)
        {
            var activeCancel = await dbContext.Endorsements.AsNoTracking()
                .Where(e => e.PolicyId == id && e.Type == EndorsementTypes.CancelPolicy
                    && e.ReversedAt == null && e.RefundAmount > 0m)
                .OrderByDescending(e => e.IssueDate)
                .Select(e => new { e.Id, e.RefundAmount, e.RefundPaidOn })
                .FirstOrDefaultAsync(ct);
            if (activeCancel is not null)
            {
                var refundPayment = await dbContext.Payments.AsNoTracking()
                    .Where(p => p.EndorsementId == activeCancel.Id
                        && p.Method == WellKnownPaymentMethods.CancellationRefund && !p.IsDeleted)
                    .Select(p => new { p.PaidOn, p.ReferenceNo, p.CashBoxId, p.BankAccountId })
                    .FirstOrDefaultAsync(ct);

                string? fundName = null;
                if (refundPayment?.CashBoxId is { } boxId)
                {
                    fundName = await dbContext.CashBoxes.AsNoTracking()
                        .Where(b => b.Id == boxId).Select(b => b.Name).FirstOrDefaultAsync(ct);
                }
                else if (refundPayment?.BankAccountId is { } accountId)
                {
                    var account = await dbContext.BankAccounts.AsNoTracking()
                        .Where(a => a.Id == accountId)
                        .Select(a => new { a.BankName, a.AccountNumber }).FirstOrDefaultAsync(ct);
                    if (account is not null)
                    {
                        fundName = $"{account.BankName} — {account.AccountNumber}";
                    }
                }

                cancellationRefund = new PolicyCancellationRefundDto(
                    activeCancel.RefundAmount!.Value,
                    refundPayment?.PaidOn ?? activeCancel.RefundPaidOn ?? IranClock.Today(),
                    fundName,
                    refundPayment?.ReferenceNo);
            }
        }

        return Ok(new PolicyFileDto(
            policy.Id, policy.PolicyNumber, policy.CustomerId, policy.Customer.FullName, policy.InsuranceLine.NameFa, policy.Status.ToString(),
            policy.NetPremium, policy.ServiceFee, policy.Levies, policy.VatAmount, policy.TotalReceivable, policy.DownPayment,
            policy.DownPaymentDueDate, downPaymentReceived, policy.Marketer?.FullName, policy.MarketerId,
            installments, endorsements, commissions, timeline,
            policy.IssueDate, policy.StartDate, policy.EndDate, policy.InstallmentCount, policy.InsurerName,
            policy.Vehicle?.PlateNormalized ?? policy.Vehicle?.Plate, policy.Vehicle?.VehicleType, policy.Vehicle?.ManufactureYear,
            policy.Vehicle?.Chassis, policy.Vehicle?.EngineNumber, policy.Vehicle?.Vin,
            policy.PropertySubject?.Address, policy.PropertySubject?.PostalCode, policy.PropertySubject?.Occupation?.Title,
            policy.CancellationReason, policy.CancelledAt, Convert.ToBase64String(policy.RowVersion),
            cancellationRefund,
            new PolicyCustomerContactDto(
                policy.Customer.Id, policy.Customer.FullName, policy.Customer.FirstName,
                policy.Customer.LastName, policy.Customer.Mobile, policy.Customer.EmergencyMobile,
                policy.Customer.Address, policy.Customer.PostalCode),
            policy.InsuranceLineId, policy.InsuranceLine.RequiresVehicle,
            policy.InsuranceLine.RequiresProperty, policy.InsuranceLine.RequiresOccupation,
            policy.Vehicle is { } vehicle
                ? new PolicyVehicleCorrectionDto(
                    (int)vehicle.PlateType, vehicle.PlateTwoDigit, vehicle.PlateLetter,
                    vehicle.PlateThreeDigit, vehicle.PlateIranCode, vehicle.Plate, vehicle.Vin,
                    vehicle.Chassis, vehicle.Make, vehicle.Model, vehicle.Year, vehicle.EngineNumber,
                    vehicle.VehicleType, vehicle.ManufactureYear)
                : null,
            policy.PropertySubject is { } property
                ? new PolicyPropertyCorrectionDto(
                    property.Address, property.PostalCode, property.Type, property.Value,
                    property.OccupationId, property.Occupation?.Title)
                : null));
    }
}

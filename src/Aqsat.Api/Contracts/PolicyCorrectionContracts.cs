using System.ComponentModel.DataAnnotations;

namespace Aqsat.Api.Contracts;

/// <summary>
/// اصلاح اطلاعات ثبتی بیمه‌نامه — issuance date, coverage dates, insurance line and the
/// insured vehicle/property. Allowed only before any payment is recorded, because these fields
/// drive the schedule, the VAT locked at issuance and the comparison reports. The reason is
/// mandatory and the before/after values ride into the audit history row.
/// </summary>
public sealed record CorrectPolicyInfoRequest(
    DateOnly IssueDate,
    DateOnly StartDate,
    DateOnly EndDate,
    Guid InsuranceLineId,
    VehicleInput? Vehicle,
    PropertySubjectInput? Property,
    [MaxLength(200)] string? Reason = null);

/// <summary>Numbers after the correction — server recomputed, never accepted from the client.</summary>
public sealed record PolicyInfoCorrectionResultDto(
    DateOnly IssueDate, DateOnly StartDate, DateOnly EndDate, Guid InsuranceLineId,
    decimal VatAmount, decimal TotalReceivable);

/// <summary>
/// Corrects the shared customer profile from the policy file (name, mobile, emergency mobile,
/// address, postal code). The customer row is shared by every policy of that customer, so the
/// change follows all their files; the reason is mandatory and the history records before/after.
/// </summary>
public sealed record UpdatePolicyCustomerRequest(
    [MaxLength(60)] string? FirstName,
    [MaxLength(80)] string? LastName,
    [MaxLength(15)] string? Mobile,
    [MaxLength(15)] string? EmergencyMobile,
    [MaxLength(400)] string? Address,
    [MaxLength(10)] string? PostalCode,
    [MaxLength(200)] string? Reason = null);

public sealed record PolicyCustomerContactDto(
    Guid CustomerId, string FullName, string? FirstName, string? LastName, string? Mobile,
    string? EmergencyMobile, string? Address, string? PostalCode);

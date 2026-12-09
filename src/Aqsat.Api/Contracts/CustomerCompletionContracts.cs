using Aqsat.Domain.Enums;

namespace Aqsat.Api.Contracts;

/// <summary>docs/TASK-25-IDENTITY-VEHICLE.md §3 — the completion widget's counts. The original two
/// (mobile/national ID) explain which feature breaks; the three added 2026-09-07 after a
/// production incident (a national ID stored as lastName) cover every remaining required field, so
/// a "1 incomplete, 0 and 0" widget never hides what is actually missing.</summary>
public sealed record IncompleteProfileSummaryDto(
    int Total, int WithoutMobile, int WithoutNationalId,
    int WithoutAddress, int WithoutPostalCode, int WithoutName);

/// <summary>National ID is masked here (CLAUDE.md rule 12) — the completion grid lets an agent
/// fill in a MISSING value, not read an existing one back.</summary>
public sealed record CustomerIncompleteRowDto(
    Guid Id, string FullName, string? FirstName, string? LastName,
    bool HasNationalId, string? Mobile, string? EmergencyMobile, string? Address, string? PostalCode, bool IsProfileComplete);

/// <summary>All fields optional — a row can be completed across more than one save (§3's
/// "ذخیرهٔ خودکار هر ردیف"). Only fields actually present here are validated and written.</summary>
public sealed record CompleteCustomerProfileRequest(
    string? FirstName, string? LastName, string? NationalId,
    string? Mobile, string? EmergencyMobile, string? Address, string? PostalCode,
    string? PassportNumber = null, DateOnly? PassportExpiry = null);

/// <summary>PUT /api/customers/{id}/name — the name correction path (owner request). Both parts are
/// required: FullName is recomposed from them so every list, statement and SMS follows along.
/// Caps mirror the columns (nvarchar(60)/nvarchar(80)).</summary>
public sealed record UpdateCustomerNameRequest(
    [System.ComponentModel.DataAnnotations.MaxLength(60)] string FirstName,
    [System.ComponentModel.DataAnnotations.MaxLength(80)] string LastName);

/// <summary>The small result the name dialog needs — no reason to refetch the whole file.</summary>
public sealed record CustomerNameDto(Guid CustomerId, string FullName, string? FirstName, string? LastName);

/// <summary>One profile row for the issuance wizard's step-1 lookup (GET /api/customers/lookup).
/// The national ID travels in FULL: CLAUDE.md rule 12 was rewritten by owner decision 2026-08-28 —
/// it is plaintext at rest and shown unmasked everywhere, because it is the wizard's entry key, not
/// a secret to hide.</summary>
public sealed record CustomerLookupProfileDto(
    Guid Id, string FullName, string? FirstName, string? LastName, string? NationalId,
    string? Mobile, string? EmergencyMobile, string? Address, string? PostalCode, bool IsProfileComplete,
    CustomerKind Kind = CustomerKind.Iranian, string? PassportNumber = null, DateOnly? PassportExpiry = null,
    string? GuarantorName = null, string? GuarantorMobile = null);

/// <summary>Found=false for a valid-but-unknown ID (the wizard then offers inline new-customer
/// registration); PolicyCount lets the UI surface "این مشتری N بیمهنامه دارد" before issuing
/// another one.</summary>
public sealed record CustomerLookupResultDto(bool Found, CustomerLookupProfileDto? Customer, int PolicyCount);

/// <summary>POST /api/customers — registering a brand-new customer BEFORE any policy exists, so a
/// pre-issuance credit-check portal link can be sent on the very first visit (owner decision
/// 2026-09-03). NationalId and Mobile are required here — unlike the issuance form's inline
/// registration, this endpoint exists specifically to buy inquiries and send an SMS.</summary>
public sealed record CreateCustomerRequest(
    string? FirstName, string? LastName, string? NationalId, string? Mobile,
    string? EmergencyMobile, string? PostalCode, string? Address,
    /// <summary>Which identity document identifies this customer — decides which identifier is
    /// required and whether external credit inquiries ever run (owner decision 2026-09-21).</summary>
    CustomerKind Kind = CustomerKind.Iranian,
    /// <summary>Required for ForeignPassportOnly; optional for the other kinds.</summary>
    string? PassportNumber = null, DateOnly? PassportExpiry = null,
    /// <summary>نام کسی که مشتری را تایید کرده است (ضامن تاییدیه) — فقط هنگام ثبت مشتری جدید
    /// در گام ۱ emisión; اختیاری و در پرونده مشتری قابل مشاهده است.</summary>
    string? GuarantorName = null,
    /// <summary>شماره همراه ضامن تاییدیه — همراه با GuarantorName ثبت می‌شود، انتخابی است.</summary>
    string? GuarantorMobile = null);

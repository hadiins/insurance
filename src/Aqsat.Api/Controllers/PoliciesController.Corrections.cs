using System.Data;
using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Application.Numbering;
using Aqsat.Application.Schedule;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// Two pre-payment data-entry corrections with an audit trail:
/// 1) «اصلاح اطلاعات بیمه‌نامه» — dates, insurance line and insured vehicle/property. The issuer
///    typed the wrong values; until any money is recorded the file can be fixed directly instead
///    of cancelling and reissuing. VAT is re-derived from the corrected issue date, open
///    installments are re-planned from the corrected coverage window, and pending commission
///    slices follow the new schedule.
/// 2) «ویرایش اطلاعات مشتری» — the shared customer profile (name, mobile, emergency mobile,
///    address, postal code) corrected from the policy file. The change follows all the customer's
///    policies and every affected file's history records the before/after values.
/// Both require a reason and reject a cancelled policy. Once any payment exists, the policy file
/// correction is rejected; changing the line or start date gets its own explicit message.
/// </summary>
public sealed partial class PoliciesController
{
    private const int HistoryDescriptionMaxLength = 390;

    [HttpPut("{id:guid}/info")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<PolicyInfoCorrectionResultDto>> CorrectPolicyInfo(
        Guid id, CorrectPolicyInfoRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ValidationProblem("ثبت دلیل اصلاح اطلاعات الزامی است.");
        }
        if (reason.Length > 200)
        {
            reason = reason[..200];
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, ct);

        var policy = await dbContext.Policies
            .Include(p => p.InsuranceLine)
            .Include(p => p.Vehicle)
            .Include(p => p.PropertySubject)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status == PolicyStatus.Cancelled)
        {
            return ValidationProblem("بیمه‌نامهٔ باطل‌شده قابل اصلاح اطلاعات نیست؛ بیمه‌نامهٔ درست را از نو صادر کنید.");
        }
        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return ValidationProblem("در این وضعیت امکان اصلاح اطلاعات بیمه‌نامه وجود ندارد.");
        }

        var line = await dbContext.InsuranceLines.AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == request.InsuranceLineId && l.IsActive, ct);
        if (line is null)
        {
            return ValidationProblem("رشتهٔ بیمهٔ فعال یافت نشد.");
        }

        var installments = await dbContext.Installments
            .Where(i => i.PolicyId == policy.Id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);
        var installmentIds = installments.Select(i => i.Id).ToList();
        var anyPayment = await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => !p.IsDeleted
                && (p.InstallmentIdHint == policy.Id || installmentIds.Contains(p.InstallmentIdHint)), ct);

        if (anyPayment || installments.Any(i => i.PaidAmount > 0m))
        {
            if (policy.InsuranceLineId != request.InsuranceLineId)
            {
                return ValidationProblem(
                    "بعد از ثبت پرداخت، تغییر خط بیمه مجاز نیست؛ برای اصلاح از الحاقیه یا مسیر مربوطه استفاده کنید.");
            }
            if (policy.StartDate != request.StartDate)
            {
                return ValidationProblem(
                    "بعد از ثبت پرداخت، تغییر تاریخ شروع مجاز نیست؛ برای اصلاح از الحاقیه یا مسیر مربوطه استفاده کنید.");
            }
            return ValidationProblem(
                "بعد از ثبت پرداخت، اصلاح اطلاعات بیمه‌نامه مجاز نیست؛ اصلاح را پیش از ثبت پرداخت انجام دهید.");
        }

        if (line.RequiresVehicle && IsEmptyVehicle(request.Vehicle))
        {
            return ValidationProblem("این رشتهٔ بیمه نیاز به مشخصات خودرو دارد.");
        }
        if (line.RequiresProperty && (request.Property is null || string.IsNullOrWhiteSpace(request.Property.Address)))
        {
            return ValidationProblem("این رشتهٔ بیمه نیاز به مشخصات ملک دارد.");
        }
        if (line.RequiresOccupation && request.Property?.OccupationId is null)
        {
            return ValidationProblem("این رشتهٔ بیمه نیاز به تعیین شغل بیمه‌شده دارد.");
        }

        var plateError = request.Vehicle is null ? null : VehiclePlateValidator.Validate(request.Vehicle);
        if (plateError is not null)
        {
            return ValidationProblem(plateError);
        }

        if (request.Property is { Value: < 0 })
        {
            return ValidationProblem("ارزش ملک نمی‌تواند منفی باشد.");
        }

        var manufactureYear = request.Vehicle is null
            ? null
            : VehicleManufactureYear.Normalize(request.Vehicle.ManufactureYear);
        if (request.Vehicle?.ManufactureYear is not null && manufactureYear is null)
        {
            return ValidationProblem("سال ساخت خودرو معتبر نیست؛ سال شمسی یا میلادی وارد کنید.");
        }

        // Coverage-shape rules without the issuance "today ± N years" window: an older or
        // imported policy must still be able to correct its vehicle or line without being forced
        // to change its historical dates. The relative checks still catch a Jalali/Gregorian
        // mix-up on the coverage window.
        if (request.StartDate < request.IssueDate.AddMonths(-1) || request.StartDate > request.IssueDate.AddMonths(1))
        {
            return ValidationProblem("تاریخ شروع باید حداکثر یک ماه قبل یا بعد از تاریخ ثبت باشد.");
        }
        if (request.EndDate <= request.StartDate)
        {
            return ValidationProblem("تاریخ پایان باید بعد از تاریخ شروع باشد.");
        }
        var minEndDate = DueDateCalculator.AddPersianMonths(request.StartDate, 1);
        var maxEndDate = DueDateCalculator.AddPersianMonths(request.StartDate, 12);
        if (request.EndDate < minEndDate || request.EndDate > maxEndDate)
        {
            return ValidationProblem(
                $"تاریخ پایان باید بین {minEndDate:yyyy-MM-dd} و {maxEndDate:yyyy-MM-dd} باشد (حداقل ۱ ماه، حداکثر ۱ سال شمسی).");
        }

        var vatRatePercent = await dbContext.VatRates.AsNoTracking()
            .Where(r => r.EffectiveFrom <= request.IssueDate
                && (r.EffectiveTo == null || r.EffectiveTo >= request.IssueDate))
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => (decimal?)r.RatePercent)
            .FirstOrDefaultAsync(ct);
        var newVat = VatCalculator.Amount(policy.ServiceFee, vatRatePercent);
        var newTotal = policy.NetPremium + policy.Levies + policy.ServiceFee + newVat;
        if (newTotal <= 0m)
        {
            return ValidationProblem("مبلغ کل جدید بیمه‌نامه باید مثبت باشد.");
        }

        SchedulePlan? plan = null;
        if (policy.IsInstallment && policy.InstallmentCount > 0)
        {
            if (installments.Count != policy.InstallmentCount)
            {
                return ValidationProblem("اقساط این بیمه‌نامه با تعداد ثبت‌شده همخوانی ندارد؛ صفحه را دوباره بارگذاری کنید.");
            }

            var (planned, scheduleError) = await PlanScheduleAsync(
                policy.AgencyId, newTotal, request.StartDate, request.EndDate,
                policy.DownPayment, policy.InstallmentCount, ct);
            if (scheduleError is not null)
            {
                return ValidationProblem(scheduleError);
            }
            plan = planned;
        }

        var changes = BuildInfoChanges(policy, request, line, manufactureYear, installments.Count > 0 ? plan : null);
        if (changes.Count == 0)
        {
            return ValidationProblem("هیچ تغییری وارد نشده است.");
        }

        policy.IssueDate = request.IssueDate;
        policy.StartDate = request.StartDate;
        policy.EndDate = request.EndDate;
        policy.InsuranceLineId = line.Id;
        policy.VatAmount = newVat;

        if (!IsEmptyVehicle(request.Vehicle))
        {
            ApplyVehicle(policy, request.Vehicle!);
        }
        else if (!line.RequiresVehicle)
        {
            policy.VehicleId = null;
            policy.Vehicle = null;
        }

        if (request.Property is not null && !string.IsNullOrWhiteSpace(request.Property.Address))
        {
            ApplyProperty(policy, request.Property);
        }
        else if (!line.RequiresProperty)
        {
            policy.PropertySubjectId = null;
            policy.PropertySubject = null;
        }

        if (plan is not null)
        {
            for (var index = 0; index < installments.Count; index++)
            {
                var row = plan.Rows[index];
                installments[index].SeqNo = row.SeqNo;
                installments[index].DueDate = row.DueDate;
                installments[index].SettlementDeadline = row.SettlementDeadline;
                installments[index].Amount = row.Amount;
                installments[index].PaidAmount = 0m;
                installments[index].Status = InstallmentStatus.Unpaid;
                installments[index].IsManuallyEdited = false;
            }

            var (_, _, commissionError) = await ReallocateEndorsementCommissionsAsync(
                policy, installments, policy.NetPremium, newTotal, false, ct);
            if (commissionError is not null)
            {
                return ValidationProblem(commissionError);
            }
        }

        var summary = $"اصلاح اطلاعات بیمه‌نامه {policy.PolicyNumber} — دلیل: {reason}؛ " + string.Join("؛ ", changes);
        if (summary.Length > HistoryDescriptionMaxLength)
        {
            summary = summary[..HistoryDescriptionMaxLength];
        }
        policy.HistorySummary = summary;

        // A correction may touch only the vehicle/property rows; force the policy row modified so
        // the shared audit interceptor still writes one history row for this save.
        dbContext.Entry(policy).Property(p => p.VatAmount).IsModified = true;

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ValidationProblem("این بیمه‌نامه همزمان توسط کاربر دیگری تغییر کرده است. صفحه را دوباره بارگذاری کنید.");
        }
        finally
        {
            policy.HistorySummary = null;
        }

        await tx.CommitAsync(ct);

        return Ok(new PolicyInfoCorrectionResultDto(
            policy.IssueDate, policy.StartDate, policy.EndDate, policy.InsuranceLineId,
            policy.VatAmount, policy.TotalReceivable));
    }

    [HttpPut("{id:guid}/customer")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<PolicyCustomerContactDto>> UpdatePolicyCustomer(
        Guid id, UpdatePolicyCustomerRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ValidationProblem("ثبت دلیل ویرایش اطلاعات مشتری الزامی است.");
        }
        if (reason.Length > 200)
        {
            reason = reason[..200];
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        var policy = await dbContext.Policies
            .Include(p => p.Customer)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var customer = policy.Customer;

        var firstName = request.FirstName?.Trim();
        var lastName = request.LastName?.Trim();
        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName))
        {
            return ValidationProblem("نام و نام خانوادگی مشتری الزامی است.");
        }
        if (PersonNameValidator.IsDigitsOnly(firstName) || PersonNameValidator.IsDigitsOnly(lastName))
        {
            return ValidationProblem("نام و نام خانوادگی نمی‌تواند فقط عدد باشد.");
        }

        if (string.IsNullOrWhiteSpace(request.Mobile) || !MobileNumberValidator.IsValid(request.Mobile))
        {
            return ValidationProblem("شمارهٔ موبایل نامعتبر است.");
        }
        var mobile = MobileNumberValidator.Normalize(request.Mobile);

        string? emergency = null;
        if (!string.IsNullOrWhiteSpace(request.EmergencyMobile))
        {
            if (!MobileNumberValidator.IsValid(request.EmergencyMobile))
            {
                return ValidationProblem("شمارهٔ موبایل اضطراری نامعتبر است.");
            }
            emergency = MobileNumberValidator.Normalize(request.EmergencyMobile);
            if (emergency == mobile)
            {
                return ValidationProblem("موبایل اضطراری نباید با موبایل اصلی یکسان باشد.");
            }
        }

        string? address = null;
        if (!string.IsNullOrWhiteSpace(request.Address))
        {
            address = request.Address.Trim();
            if (address.Length < 10)
            {
                return ValidationProblem("آدرس باید حداقل ۱۰ کاراکتر باشد.");
            }
        }

        string? postalCode = null;
        if (!string.IsNullOrWhiteSpace(request.PostalCode))
        {
            postalCode = DigitNormalizer.ToLatin(request.PostalCode).Trim();
            if (postalCode.Length != 10 || !postalCode.All(char.IsAsciiDigit))
            {
                return ValidationProblem("کد پستی باید دقیقاً ۱۰ رقم باشد.");
            }
        }

        var changes = new List<string>();
        var oldName = customer.FullName;
        var newName = PersonName.Compose(firstName, lastName);
        if (!string.Equals(oldName, newName, StringComparison.Ordinal)
            || !string.Equals(customer.FirstName, firstName, StringComparison.Ordinal)
            || !string.Equals(customer.LastName, lastName, StringComparison.Ordinal))
        {
            changes.Add($"نام: {Short(oldName)} ← {Short(newName)}");
        }
        if (!string.Equals(customer.Mobile, mobile, StringComparison.Ordinal))
        {
            changes.Add($"موبایل: {Short(customer.Mobile)} ← {Short(mobile)}");
        }
        if (!string.Equals(customer.EmergencyMobile, emergency, StringComparison.Ordinal))
        {
            changes.Add($"موبایل اضطراری: {Short(customer.EmergencyMobile)} ← {Short(emergency)}");
        }
        if (!string.Equals(customer.Address, address, StringComparison.Ordinal))
        {
            changes.Add($"آدرس: {Short(customer.Address)} ← {Short(address)}");
        }
        if (!string.Equals(customer.PostalCode, postalCode, StringComparison.Ordinal))
        {
            changes.Add($"کد پستی: {Short(customer.PostalCode)} ← {Short(postalCode)}");
        }

        if (changes.Count == 0)
        {
            return ValidationProblem("هیچ تغییری وارد نشده است.");
        }

        if (!string.Equals(customer.Mobile, mobile, StringComparison.Ordinal))
        {
            // A corrected number has not been verified yet.
            customer.MobileVerifiedAt = null;
        }
        customer.FirstName = firstName;
        customer.LastName = lastName;
        customer.FullName = newName;
        customer.Mobile = mobile;
        customer.EmergencyMobile = emergency;
        customer.Address = address;
        customer.PostalCode = postalCode;

        var changeText = string.Join("؛ ", changes);
        var currentSummary = BuildCustomerSummary(policy.PolicyNumber, reason, changeText);
        policy.HistorySummary = currentSummary;

        // The customer row is shared: every other live policy of this customer gets its own audit
        // row so each file's history tab shows the same correction. The current policy's row is
        // written by the shared interceptor when the forced-modified policy saves.
        var otherPolicies = await dbContext.Policies.AsNoTracking()
            .Where(p => p.CustomerId == customer.Id && p.Id != policy.Id)
            .Select(p => new { p.Id, p.PolicyNumber, p.AgencyId })
            .ToListAsync(ct);
        var occurredAt = DateTimeOffset.UtcNow;
        foreach (var other in otherPolicies)
        {
            dbContext.AuditEntries.Add(new AuditEntry
            {
                AgencyId = other.AgencyId,
                UserId = currentUser.UserId,
                UserDisplayName = currentUser.DisplayName,
                EntityType = nameof(Customer),
                EntityId = customer.Id,
                PolicyId = other.Id,
                Action = AuditAction.Updated,
                Description = BuildCustomerSummary(other.PolicyNumber, reason, changeText),
                OccurredAt = occurredAt,
                IpAddress = CurrentRequestContext.IpAddress,
            });
        }

        dbContext.Entry(policy).Property(p => p.VatAmount).IsModified = true;

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ValidationProblem("اطلاعات همزمان توسط کاربر دیگری تغییر کرده است. صفحه را دوباره بارگذاری کنید.");
        }
        finally
        {
            policy.HistorySummary = null;
        }

        await tx.CommitAsync(ct);

        return Ok(new PolicyCustomerContactDto(
            customer.Id, customer.FullName, customer.FirstName, customer.LastName,
            customer.Mobile, customer.EmergencyMobile, customer.Address, customer.PostalCode));
    }

    private static string BuildCustomerSummary(string policyNumber, string reason, string changeText)
    {
        var summary = $"اصلاح اطلاعات مشتری از پروندهٔ {policyNumber} — دلیل: {reason}؛ {changeText}";
        return summary.Length > HistoryDescriptionMaxLength
            ? summary[..HistoryDescriptionMaxLength]
            : summary;
    }

    private static string Short(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "خالی";
        }
        var trimmed = value.Trim();
        return trimmed.Length > 35 ? trimmed[..35] + "…" : trimmed;
    }

    private static List<string> BuildInfoChanges(
        Policy policy, CorrectPolicyInfoRequest request, InsuranceLine line,
        int? manufactureYear, SchedulePlan? plan)
    {
        var changes = new List<string>();
        if (policy.IssueDate != request.IssueDate)
        {
            changes.Add($"تاریخ ثبت: {policy.IssueDate:yyyy-MM-dd} ← {request.IssueDate:yyyy-MM-dd}");
        }
        if (policy.StartDate != request.StartDate)
        {
            changes.Add($"تاریخ شروع: {policy.StartDate:yyyy-MM-dd} ← {request.StartDate:yyyy-MM-dd}");
        }
        if (policy.EndDate != request.EndDate)
        {
            changes.Add($"تاریخ پایان: {policy.EndDate:yyyy-MM-dd} ← {request.EndDate:yyyy-MM-dd}");
        }
        if (policy.InsuranceLineId != line.Id)
        {
            changes.Add($"خط بیمه: {policy.InsuranceLine.NameFa} ← {line.NameFa}");
        }

        var oldVehicle = policy.Vehicle;
        var newVehicle = IsEmptyVehicle(request.Vehicle) ? null : request.Vehicle;
        if (newVehicle is not null)
        {
            var (newPlate, newTwo, newLetter, newThree, newIran) = ComposePlate(newVehicle);
            if (oldVehicle is null)
            {
                changes.Add($"خودرو: بدون خودرو ← پلاک {Short(newPlate)}");
            }
            else
            {
                var oldPlate = oldVehicle.PlateNormalized ?? oldVehicle.Plate;
                if (!Same(oldPlate, newPlate))
                {
                    changes.Add($"پلاک: {Short(oldPlate)} ← {Short(newPlate)}");
                }
                AddIfChanged(changes, "نوع خودرو", oldVehicle.VehicleType, newVehicle.VehicleType);
                AddIfChanged(changes, "سال ساخت", oldVehicle.ManufactureYear?.ToString(), manufactureYear?.ToString());
                AddIfChanged(changes, "شاسی", oldVehicle.Chassis, newVehicle.Chassis);
                AddIfChanged(changes, "شمارهٔ موتور", oldVehicle.EngineNumber, newVehicle.EngineNumber);
                AddIfChanged(changes, "VIN", oldVehicle.Vin, newVehicle.Vin);
                AddIfChanged(changes, "پلاک (اجزا)", oldVehicle.PlateTwoDigit + "/" + oldVehicle.PlateLetter + "/" + oldVehicle.PlateThreeDigit + "/" + oldVehicle.PlateIranCode, newTwo + "/" + newLetter + "/" + newThree + "/" + newIran);
            }
        }
        else if (oldVehicle is not null && !line.RequiresVehicle)
        {
            changes.Add($"خودرو: حذف از بیمه‌نامه (پلاک {Short(oldVehicle.PlateNormalized ?? oldVehicle.Plate)})");
        }

        var oldProperty = policy.PropertySubject;
        var newProperty = request.Property is { } p && !string.IsNullOrWhiteSpace(p.Address) ? p : null;
        if (newProperty is not null)
        {
            if (oldProperty is null)
            {
                changes.Add($"ملک: بدون ملک ← {Short(newProperty.Address)}");
            }
            else
            {
                AddIfChanged(changes, "آدرس ملک", oldProperty.Address, newProperty.Address);
                AddIfChanged(changes, "کد پستی ملک", oldProperty.PostalCode, newProperty.PostalCode);
                AddIfChanged(changes, "نوع ملک", oldProperty.Type, newProperty.Type);
                if (oldProperty.Value != newProperty.Value)
                {
                    changes.Add($"ارزش ملک: {Short(oldProperty.Value?.ToString("0"))} ← {Short(newProperty.Value?.ToString("0"))}");
                }
                if (oldProperty.OccupationId != newProperty.OccupationId)
                {
                    changes.Add($"شغل بیمه‌شده: {Short(oldProperty.Occupation?.Title)} ← شناسهٔ {Short(newProperty.OccupationId?.ToString())}");
                }
            }
        }
        else if (oldProperty is not null && !line.RequiresProperty)
        {
            changes.Add($"ملک: حذف از بیمه‌نامه ({Short(oldProperty.Address)})");
        }

        if (plan is not null
            && (policy.StartDate != request.StartDate || policy.EndDate != request.EndDate || policy.IssueDate != request.IssueDate))
        {
            changes.Add("اقساط باز از نو محاسبه و بازچینی شد");
        }
        if (policy.IssueDate != request.IssueDate)
        {
            changes.Add("مالیات بر ارزش افزوده از نو محاسبه شد");
        }

        return changes;
    }

    private static void AddIfChanged(List<string> changes, string label, string? oldValue, string? newValue)
    {
        var oldTrimmed = string.IsNullOrWhiteSpace(oldValue) ? null : oldValue.Trim();
        var newTrimmed = string.IsNullOrWhiteSpace(newValue) ? null : newValue.Trim();
        if (!string.Equals(oldTrimmed, newTrimmed, StringComparison.Ordinal))
        {
            changes.Add($"{label}: {Short(oldTrimmed)} ← {Short(newTrimmed)}");
        }
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(string.IsNullOrWhiteSpace(a) ? null : a.Trim(),
            string.IsNullOrWhiteSpace(b) ? null : b.Trim(), StringComparison.Ordinal);

    private static (string? Plate, string? Two, string? Letter, string? Three, string? Iran) ComposePlate(VehicleInput v)
    {
        var isMotorcycle = VehiclePlateValidator.IsMotorcycle(v.PlateType);
        var hasStructuredPlate = isMotorcycle
            ? !string.IsNullOrWhiteSpace(v.PlateTwoDigit) && !string.IsNullOrWhiteSpace(v.PlateThreeDigit)
            : !string.IsNullOrWhiteSpace(v.PlateTwoDigit) && !string.IsNullOrWhiteSpace(v.PlateLetter)
                && !string.IsNullOrWhiteSpace(v.PlateThreeDigit) && !string.IsNullOrWhiteSpace(v.PlateIranCode);
        if (!hasStructuredPlate)
        {
            return (v.Plate, null, null, null, null);
        }
        var two = DigitNormalizer.ToLatin(v.PlateTwoDigit!);
        var three = DigitNormalizer.ToLatin(v.PlateThreeDigit!);
        if (isMotorcycle)
        {
            return (PlateParser.ComposeMotorcycle(two, three), two, null, three, null);
        }
        var letter = v.PlateLetter!;
        var iran = DigitNormalizer.ToLatin(v.PlateIranCode!);
        return (PlateParser.Compose(two, letter, three, iran), two, letter, three, iran);
    }

    private void ApplyVehicle(Policy policy, VehicleInput v)
    {
        var isMotorcycle = VehiclePlateValidator.IsMotorcycle(v.PlateType);
        var hasStructuredPlate = isMotorcycle
            ? !string.IsNullOrWhiteSpace(v.PlateTwoDigit) && !string.IsNullOrWhiteSpace(v.PlateThreeDigit)
            : !string.IsNullOrWhiteSpace(v.PlateTwoDigit) && !string.IsNullOrWhiteSpace(v.PlateLetter)
                && !string.IsNullOrWhiteSpace(v.PlateThreeDigit) && !string.IsNullOrWhiteSpace(v.PlateIranCode);

        var vehicle = policy.Vehicle;
        if (vehicle is null)
        {
            vehicle = new Vehicle { AgencyId = policy.AgencyId };
            dbContext.Vehicles.Add(vehicle);
            policy.Vehicle = vehicle;
        }

        // A legacy free-text plate arrives in Plate with no structured parts. Keep whatever the
        // policy already had when the request carries no plate at all, so a vehicle-only edit
        // (type, chassis, …) can never wipe an existing plate.
        var hasFreeTextPlate = !hasStructuredPlate && !string.IsNullOrWhiteSpace(v.Plate);
        if (hasStructuredPlate || hasFreeTextPlate)
        {
            vehicle.Plate = hasStructuredPlate
                ? isMotorcycle
                    ? PlateParser.ComposeMotorcycle(
                        DigitNormalizer.ToLatin(v.PlateTwoDigit!), DigitNormalizer.ToLatin(v.PlateThreeDigit!))
                    : PlateParser.Compose(
                        DigitNormalizer.ToLatin(v.PlateTwoDigit!), v.PlateLetter!,
                        DigitNormalizer.ToLatin(v.PlateThreeDigit!), DigitNormalizer.ToLatin(v.PlateIranCode!))
                : v.Plate!.Trim();
            vehicle.PlateNormalized = hasStructuredPlate ? vehicle.Plate : null;
            vehicle.PlateType = v.PlateType is { } pt ? (PlateType)pt : PlateType.Personal;
            vehicle.PlateTwoDigit = hasStructuredPlate ? DigitNormalizer.ToLatin(v.PlateTwoDigit!) : null;
            vehicle.PlateLetter = hasStructuredPlate && !isMotorcycle ? v.PlateLetter : null;
            vehicle.PlateThreeDigit = hasStructuredPlate ? DigitNormalizer.ToLatin(v.PlateThreeDigit!) : null;
            vehicle.PlateIranCode = hasStructuredPlate && !isMotorcycle ? DigitNormalizer.ToLatin(v.PlateIranCode!) : null;
        }
        vehicle.Vin = v.Vin;
        vehicle.Chassis = v.Chassis;
        vehicle.Make = v.Make;
        vehicle.Model = v.Model;
        vehicle.Year = v.Year;
        vehicle.EngineNumber = string.IsNullOrWhiteSpace(v.EngineNumber) ? null : v.EngineNumber.Trim();
        vehicle.VehicleType = string.IsNullOrWhiteSpace(v.VehicleType) ? null : v.VehicleType.Trim();
        vehicle.ManufactureYear = VehicleManufactureYear.Normalize(v.ManufactureYear);
    }

    private void ApplyProperty(Policy policy, PropertySubjectInput input)
    {
        var property = policy.PropertySubject;
        if (property is null)
        {
            property = new PropertySubject { AgencyId = policy.AgencyId };
            dbContext.PropertySubjects.Add(property);
            policy.PropertySubject = property;
        }

        property.Address = input.Address.Trim();
        property.PostalCode = input.PostalCode;
        property.Type = input.Type;
        property.Value = input.Value;
        property.OccupationId = input.OccupationId;
    }
}

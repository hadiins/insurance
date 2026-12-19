using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Application.Schedule;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Policies;

/// <summary>اصلاح اطلاعات بیمه‌نامه و ویرایش اطلاعات مشتری — before-payment data corrections
/// with recomputed VAT/schedule and before/after history.</summary>
[Collection(TestCollections.Api2)]
public class PolicyCorrectionEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public PolicyCorrectionEndpointTests(Api2Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Correcting_policy_info_recomputes_vat_and_installments_and_records_before_after()
    {
        var (client, thirdPartyLineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();

        await using (var seedContext = TestDbContextFactory.Create(TestCollections.Api2))
        {
            await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
            var bodyLineId = await seedContext.InsuranceLines
                .Where(l => l.Code == "BADANEH").Select(l => l.Id).FirstAsync();
            Assert.NotEqual(thirdPartyLineId, bodyLineId);

            // Narrow historical VAT windows so the test does not change today's rate for other
            // tests sharing this collection database.
            AgencyContext.Current = agencyId;
            seedContext.VatRates.Add(new VatRate
            {
                AgencyId = agencyId, RatePercent = 9m,
                EffectiveFrom = today.AddDays(-60), EffectiveTo = today.AddDays(-45),
            });
            seedContext.VatRates.Add(new VatRate
            {
                AgencyId = agencyId, RatePercent = 10m,
                EffectiveFrom = today.AddDays(-44), EffectiveTo = today.AddDays(-25),
            });
            await seedContext.SaveChangesAsync();
        }

        var oldIssue = today.AddDays(-50);
        var newIssue = today.AddDays(-35);
        var createResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-FIX-{Guid.NewGuid():N}"[..16], thirdPartyLineId, null, "مشتری اصلاح اطلاعات", null, null,
            Vehicle: StructuredVehicle("55", "ب", "555", "44"),
            Property: null,
            oldIssue, oldIssue, DueDateCalculator.AddPersianMonths(oldIssue, 12),
            10_000_000m, 1_000_000m, null, null, false,
            PaymentType: "installment", DownPayment: 0m, InstallmentCount: 3));
        createResponse.EnsureSuccessStatusCode();
        var created = (await createResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        var before = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;
        Assert.Equal(90_000m, before.VatAmount);
        Assert.Equal(3, before.Installments.Count);
        var oldFirstDue = before.Installments.OrderBy(i => i.SeqNo).First().DueDate;

        var correctionResponse = await client.PutAsJsonAsync($"/api/policies/{created.PolicyId}/info",
            new CorrectPolicyInfoRequest(
                newIssue, newIssue, DueDateCalculator.AddPersianMonths(newIssue, 12), thirdPartyLineId,
                StructuredVehicle("55", "ب", "555", "44", vehicleType: "پژو پارس"),
                null,
                "تاریخ ثبت و شروع به اشتباه امروز وارد شده بود"));
        correctionResponse.EnsureSuccessStatusCode();
        var corrected = (await correctionResponse.Content.ReadFromJsonAsync<PolicyInfoCorrectionResultDto>())!;

        Assert.Equal(100_000m, corrected.VatAmount);
        Assert.Equal(11_100_000m, corrected.TotalReceivable);
        Assert.Equal(0, corrected.IssueDate.CompareTo(newIssue));
        Assert.Equal(0, corrected.StartDate.CompareTo(newIssue));

        var after = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;
        Assert.Equal(100_000m, after.VatAmount);
        Assert.Equal(11_100_000m, after.TotalReceivable);
        Assert.Equal(3, after.Installments.Count);
        Assert.Equal(11_100_000m, after.Installments.Sum(i => i.Amount));
        Assert.Equal(DueDateCalculator.CalculateDueDate(newIssue, 1), after.Installments.OrderBy(i => i.SeqNo).First().DueDate);
        Assert.NotEqual(oldFirstDue, after.Installments.OrderBy(i => i.SeqNo).First().DueDate);
        Assert.Equal("پژو پارس", after.VehicleType);
        Assert.Contains(after.Timeline, t =>
            t.Description.Contains("تاریخ ثبت و شروع به اشتباه امروز وارد شده بود")
            && t.Description.Contains("تاریخ ثبت:")
            && t.Description.Contains("←")
            && t.Description.Contains("تاریخ شروع:"));
    }

    [Fact]
    public async Task Policy_info_correction_is_rejected_after_payment_with_explicit_line_and_start_messages()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        Guid bodyLineId;
        await using (var seedContext = TestDbContextFactory.Create(TestCollections.Api2))
        {
            await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
            bodyLineId = await seedContext.InsuranceLines
                .Where(l => l.Code == "BADANEH").Select(l => l.Id).FirstAsync();
        }
        var today = IranClock.Today();
        var createResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PAY-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری پرداخت‌شده", null, null,
            Vehicle: StructuredVehicle("44", "د", "444", "11"),
            Property: null,
            today, today, today.AddYears(1),
            5_000_000m, 0m, null, null, false,
            PaymentType: "cash"));
        createResponse.EnsureSuccessStatusCode();
        var created = (await createResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;
        var before = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;

        Guid cashBoxId;
        await using (var context = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            cashBoxId = await context.CashBoxes.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && c.IsActive).Select(c => c.Id).FirstAsync();
        }

        (await client.PostAsJsonAsync($"/api/policies/{created.PolicyId}/record-full-payment",
            new RecordFullPaymentRequest(before.TotalReceivable, today, "نقدی", null,
                MethodType: PaymentMethod.Cash, CashBoxId: cashBoxId)))
            .EnsureSuccessStatusCode();

        var lineChange = await client.PutAsJsonAsync($"/api/policies/{created.PolicyId}/info",
            new CorrectPolicyInfoRequest(today, today, today.AddYears(1), bodyLineId,
                StructuredVehicle("44", "د", "444", "11"), null, "اشتباه در خط بیمه"));
        Assert.Equal(HttpStatusCode.BadRequest, lineChange.StatusCode);
        Assert.Contains("بعد از ثبت پرداخت، تغییر خط بیمه مجاز نیست", await lineChange.Content.ReadAsStringAsync());

        var startChange = await client.PutAsJsonAsync($"/api/policies/{created.PolicyId}/info",
            new CorrectPolicyInfoRequest(today.AddDays(-5), today.AddDays(-5), today.AddDays(-5).AddYears(1), lineId,
                StructuredVehicle("44", "د", "444", "11"), null, "اشتباه در تاریخ شروع"));
        Assert.Equal(HttpStatusCode.BadRequest, startChange.StatusCode);
        Assert.Contains("بعد از ثبت پرداخت، تغییر تاریخ شروع مجاز نیست", await startChange.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Editing_customer_contact_from_policy_file_records_before_and_after_in_history()
    {
        var (client, lineId, _) = await SeedAsync();
        var today = IranClock.Today();
        var createResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-CUS-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری ویرایش تلفن", null, null,
            Vehicle: StructuredVehicle("22", "ب", "222", "22"),
            Property: null,
            today, today, today.AddYears(1),
            4_000_000m, 0m, null, null, false,
            PaymentType: "cash",
            CustomerFirstName: "مشتری", CustomerLastName: "ویرایش تلفن"));
        createResponse.EnsureSuccessStatusCode();
        var created = (await createResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        var updateResponse = await client.PutAsJsonAsync($"/api/policies/{created.PolicyId}/customer",
            new UpdatePolicyCustomerRequest(
                "مشتری", "ویرایش تلفن", "09121234567", "09127654321",
                "تهران، خیابان آزمایشی، پلاک ۱", "1234567890",
                "شمارهٔ همراه مشتری اشتباه ثبت شده بود"));
        updateResponse.EnsureSuccessStatusCode();
        var contact = (await updateResponse.Content.ReadFromJsonAsync<PolicyCustomerContactDto>())!;
        Assert.Equal("09121234567", contact.Mobile);
        Assert.Equal("09127654321", contact.EmergencyMobile);
        Assert.Equal("1234567890", contact.PostalCode);
        Assert.Equal("تهران، خیابان آزمایشی، پلاک ۱", contact.Address);

        var file = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;
        Assert.Equal("09121234567", file.CustomerContact!.Mobile);
        Assert.Contains(file.Timeline, t =>
            t.Description.Contains("شمارهٔ همراه مشتری اشتباه ثبت شده بود")
            && t.Description.Contains("موبایل: خالی ← 09121234567")
            && t.Description.Contains("کد پستی: خالی ← 1234567890"));
    }

    [Fact]
    public async Task Correcting_vehicle_type_preserves_a_legacy_free_text_plate()
    {
        var (client, lineId, _) = await SeedAsync();
        var today = IranClock.Today();
        var createResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-OLD-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری پلاک قدیمی", null, null,
            Vehicle: new VehicleInput("44د444", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            4_000_000m, 0m, null, null, false,
            PaymentType: "cash"));
        createResponse.EnsureSuccessStatusCode();
        var created = (await createResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;
        var before = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;
        Assert.Equal("44د444", before.VehiclePlate);

        // The edit form sends other vehicle fields without repeating the plate; the legacy plate
        // must survive instead of being wiped to null.
        var updateResponse = await client.PutAsJsonAsync($"/api/policies/{created.PolicyId}/info",
            new CorrectPolicyInfoRequest(
                today, today, today.AddYears(1), lineId,
                new VehicleInput("44د444", null, null, null, null, null, null, null, null, null, null, null, "پژو پارس"),
                null,
                "نوع خودرو اشتباه ثبت شده بود"));
        updateResponse.EnsureSuccessStatusCode();

        var after = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;
        Assert.Equal("44د444", after.VehiclePlate);
        Assert.Equal("پژو پارس", after.VehicleType);
        Assert.Contains(after.Timeline, t =>
            t.Description.Contains("نوع خودرو اشتباه ثبت شده بود")
            && t.Description.Contains("نوع خودرو: خالی ← پژو پارس"));
    }

    [Fact]
    public async Task Correcting_an_older_policy_keeps_its_historical_dates_and_changes_the_line()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        Guid bodyLineId;
        await using (var context = TestDbContextFactory.Create(TestCollections.Api2))
        {
            await InsuranceLineSeeder.EnsureSeededAsync(context);
            bodyLineId = await context.InsuranceLines
                .Where(l => l.Code == "BADANEH").Select(l => l.Id).FirstAsync();
        }
        var today = IranClock.Today();
        var createResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-AGE-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری بیمه‌نامهٔ قدیمی", null, null,
            Vehicle: StructuredVehicle("33", "س", "333", "33"),
            Property: null,
            today, today, today.AddYears(1),
            4_000_000m, 0m, null, null, false,
            PaymentType: "cash"));
        createResponse.EnsureSuccessStatusCode();
        var created = (await createResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        var oldIssue = today.AddDays(-500);
        var oldEnd = DueDateCalculator.AddPersianMonths(oldIssue, 12);
        await using (var context = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var policy = await context.Policies.FirstAsync(p => p.Id == created.PolicyId);
            policy.IssueDate = oldIssue;
            policy.StartDate = oldIssue;
            policy.EndDate = oldEnd;
            await context.SaveChangesAsync();
        }

        var updateResponse = await client.PutAsJsonAsync($"/api/policies/{created.PolicyId}/info",
            new CorrectPolicyInfoRequest(
                oldIssue, oldIssue, oldEnd, bodyLineId,
                StructuredVehicle("33", "س", "333", "33"),
                null,
                "خط بیمه به اشتباه ثالث ثبت شده بود"));
        updateResponse.EnsureSuccessStatusCode();
        var result = (await updateResponse.Content.ReadFromJsonAsync<PolicyInfoCorrectionResultDto>())!;
        Assert.Equal(0, result.IssueDate.CompareTo(oldIssue));
        Assert.Equal(0, result.StartDate.CompareTo(oldIssue));
        Assert.Equal(bodyLineId, result.InsuranceLineId);

        var after = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{created.PolicyId}/file"))!;
        Assert.Equal("بدنه", after.InsuranceLineNameFa);
        Assert.Equal(0, after.IssueDate.CompareTo(oldIssue));
        Assert.Contains(after.Timeline, t =>
            t.Description.Contains("خط بیمه به اشتباه ثالث ثبت شده بود")
            && t.Description.Contains("خط بیمه: ثالث ← بدنه"));
    }

    [Fact]
    public async Task Editing_customer_contact_records_history_in_every_policy_file_of_the_customer()
    {
        var (client, lineId, _) = await SeedAsync();
        var today = IranClock.Today();
        var firstResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-C1-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری چند پرونده", "09120000001", null,
            Vehicle: StructuredVehicle("11", "ب", "111", "11"),
            Property: null,
            today, today, today.AddYears(1),
            4_000_000m, 0m, null, null, false,
            PaymentType: "cash",
            CustomerFirstName: "مشتری", CustomerLastName: "چند پرونده"));
        firstResponse.EnsureSuccessStatusCode();
        var first = (await firstResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        var secondResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-C2-{Guid.NewGuid():N}"[..16], lineId, first.CustomerId, null, null, null,
            Vehicle: StructuredVehicle("22", "ب", "222", "22"),
            Property: null,
            today, today, today.AddYears(1),
            3_000_000m, 0m, null, null, false,
            PaymentType: "cash"));
        secondResponse.EnsureSuccessStatusCode();
        var second = (await secondResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        const string reason = "شمارهٔ همراه مشتری اشتباه ثبت شده بود";
        (await client.PutAsJsonAsync($"/api/policies/{first.PolicyId}/customer",
            new UpdatePolicyCustomerRequest(
                "مشتری", "چند پرونده", "09120000002", null,
                "تهران، خیابان نمونه، پلاک ۲", "1234567890", reason)))
            .EnsureSuccessStatusCode();

        foreach (var policyId in new[] { first.PolicyId, second.PolicyId })
        {
            var file = (await client.GetFromJsonAsync<PolicyFileDto>($"/api/policies/{policyId}/file"))!;
            Assert.Equal("09120000002", file.CustomerContact!.Mobile);
            Assert.Contains(file.Timeline, t =>
                t.Description.Contains(reason)
                && t.Description.Contains("موبایل: 09120000001 ← 09120000002")
                && t.Description.Contains($"از پروندهٔ {file.PolicyNumber}"));
        }
    }

    private static VehicleInput StructuredVehicle(
        string two, string letter, string three, string iran, string? vehicleType = null) =>
        new(null, null, null, null, null, null, 1, two, letter, three, iran, null, vehicleType);

    private async Task<(HttpClient Client, Guid LineId, Guid AgencyId)> SeedAsync()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api2);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);

        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        return (client, lineId, fixture.AgencyAId);
    }
}

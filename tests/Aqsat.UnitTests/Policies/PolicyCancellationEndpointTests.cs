using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Application.Endorsements;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Policies;

/// <summary>Owner request 2026-12-08: cancelling a policy must be reversible. The reason is
/// mandatory on both ends, the previous status is restored on reopen, pending commission slices are
/// forfeited while cancelled, and a credit-chain rejection stays terminal.</summary>
[Collection(TestCollections.Api2)]
public class PolicyCancellationEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public PolicyCancellationEndpointTests(Api2Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Cancel_requires_a_reason_forfeits_slices_and_reopen_restores_them()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var marketer = await CreateMarketerWithRateAsync(client, lineId, 10m);

        var issueDate = IranClock.Today();
        var policy = await CreateInstallmentPolicyAsync(client, lineId, marketer.Id, issueDate);
        (await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/schedule", new ScheduleRequest(1_000_000m, 3)))
            .EnsureSuccessStatusCode();

        var withoutReason = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/cancel", new { });
        Assert.Equal(HttpStatusCode.BadRequest, withoutReason.StatusCode);

        const string cancelReason = "انصراف مشتری پیش از پرداخت";
        var cancel = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/cancel", new { reason = cancelReason });
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var row = await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.PolicyId);
            Assert.Equal(PolicyStatus.Cancelled, row.Status);
            Assert.Equal(PolicyStatus.PendingConfirmation, row.StatusBeforeCancellation);
            Assert.Equal(cancelReason, row.CancellationReason);
            Assert.NotNull(row.CancelledAt);

            var slices = await verify.CommissionEntries.AsNoTracking()
                .Where(c => c.PolicyId == policy.PolicyId)
                .ToListAsync();
            Assert.NotEmpty(slices);
            Assert.All(slices, s => Assert.Equal(CommissionStatus.Forfeited, s.Status));

            Assert.True(await verify.AuditEntries.AsNoTracking()
                .AnyAsync(a => a.PolicyId == policy.PolicyId
                    && a.Description.Contains("ابطال") && a.Description.Contains(cancelReason)));
        }

        var reopenWithoutReason = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/reopen", new { });
        Assert.Equal(HttpStatusCode.BadRequest, reopenWithoutReason.StatusCode);

        var reopen = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/reopen", new { reason = "ابطال اشتباه ثبت شده بود" });
        Assert.Equal(HttpStatusCode.NoContent, reopen.StatusCode);

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var row = await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.PolicyId);
            Assert.Equal(PolicyStatus.PendingConfirmation, row.Status);

            var slices = await verify.CommissionEntries.AsNoTracking()
                .Where(c => c.PolicyId == policy.PolicyId)
                .ToListAsync();
            Assert.All(slices, s => Assert.Equal(CommissionStatus.Pending, s.Status));

            Assert.True(await verify.AuditEntries.AsNoTracking()
                .AnyAsync(a => a.PolicyId == policy.PolicyId
                    && a.Description.Contains("برگشت از ابطال")
                    && a.Description.Contains("ابطال اشتباه ثبت شده بود")));
        }
    }

    [Fact]
    public async Task Reopen_refuses_a_policy_cancelled_by_the_credit_chain_and_an_active_policy()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();
        var policy = await CreateInstallmentPolicyAsync(client, lineId, null, today);

        // Verification rejection sets Cancelled directly, without the cancellation columns.
        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var row = await verify.Policies.SingleAsync(p => p.Id == policy.PolicyId);
            row.Status = PolicyStatus.Cancelled;
            await verify.SaveChangesAsync();
        }

        var rejected = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/reopen", new { reason = "تلاش برای برگشت" });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("اعتبارسنجی", await rejected.Content.ReadAsStringAsync());

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var row = await verify.Policies.SingleAsync(p => p.Id == policy.PolicyId);
            row.Status = PolicyStatus.Active;
            await verify.SaveChangesAsync();
        }

        var active = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/reopen", new { reason = "تلاش برای برگشت" });
        Assert.Equal(HttpStatusCode.BadRequest, active.StatusCode);
        Assert.Contains("قابل برگشت", await active.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Collateral_cannot_be_registered_against_a_cancelled_policy()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var policy = await CreateInstallmentPolicyAsync(client, lineId, null, IranClock.Today());

        (await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/cancel", new { reason = "انصراف مشتری" }))
            .EnsureSuccessStatusCode();

        var response = await client.PostAsJsonAsync("/api/collateral", new CreateCollateralRequest(
            policy.PolicyId.ToString(), "ChequeSayadi", "IR010203040506070809101112", null,
            "بانک ملی", 1_000_000m, IranClock.Today().AddDays(10)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("باطل", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cancel_records_the_elapsed_coverage_share_as_an_open_receivable()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();
        var start = today.AddDays(-70);
        var policy = await CreateInstallmentPolicyAsync(client, lineId, null, start);
        (await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/schedule", new ScheduleRequest(0m, 3)))
            .EnsureSuccessStatusCode();

        var expected = CancellationDebtCalculator.Debt(10_000_000m, 0m, start, start.AddYears(1), today);
        Assert.True(expected > 0m);

        (await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/cancel", new { reason = "عدم پرداخت پیش‌پرداخت و اقساط" }))
            .EnsureSuccessStatusCode();

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var receivable = await verify.CustomerReceivables.AsNoTracking()
                .SingleAsync(r => r.PolicyId == policy.PolicyId);
            Assert.Equal(expected, receivable.Amount);
            Assert.Equal(CustomerReceivableStatus.Open, receivable.Status);
            Assert.Equal(today, receivable.IssuedOn);
        }

        var file = await client.GetFromJsonAsync<CustomerFileDto>($"/api/customers/{policy.CustomerId}/file");
        Assert.NotNull(file);
        var fromFile = Assert.Single(file!.Receivables, r => r.PolicyNumber == policy.PolicyNumber);
        Assert.Equal(expected, fromFile.Amount);
        Assert.Equal("Open", fromFile.Status);

        var aging = await client.GetFromJsonAsync<AgingReportDto>("/api/reports/aging");
        Assert.NotNull(aging);
        var row = Assert.Single(aging!.Rows, r => r.CustomerId == policy.CustomerId);
        Assert.Equal(expected, row.ReceivableOpen);
        Assert.Equal(expected, row.TotalOpen);

        // Reopening undoes the cancellation and cancels the open claim.
        (await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/reopen", new { reason = "ابطال اشتباه" }))
            .EnsureSuccessStatusCode();

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var receivable = await verify.CustomerReceivables.AsNoTracking()
                .SingleAsync(r => r.PolicyId == policy.PolicyId);
            Assert.Equal(CustomerReceivableStatus.Cancelled, receivable.Status);
        }

        var agingAfter = await client.GetFromJsonAsync<AgingReportDto>("/api/reports/aging");
        var afterReopen = Assert.Single(agingAfter!.Rows, r => r.CustomerId == policy.CustomerId);
        Assert.Equal(0m, afterReopen.ReceivableOpen);
    }

    [Fact]
    public async Task Cancel_preview_blocks_a_paid_policy_and_reports_the_receivable_debt()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();
        var start = today.AddDays(-70);
        var policy = await CreateInstallmentPolicyAsync(client, lineId, null, start);
        var (installmentId, cashBoxId) = await PrepareActiveInstallmentPolicyAsync(client, agencyId, policy.PolicyId);

        const decimal collected = 500_000m;
        await RecordPaymentAsync(client, installmentId, cashBoxId, collected, today);

        var expectedDebt = CancellationDebtCalculator.Debt(
            10_000_000m, collected, start, start.AddYears(1), today);
        Assert.True(expectedDebt > 0m);
        var (_, expectedElapsedMonths, expectedTotalMonths, expectedElapsedPremium) =
            CancellationRefundCalculator.Suggest(10_000_000m, collected, start, start.AddYears(1), today);

        var preview = await client.GetFromJsonAsync<CancelPreviewDto>(
            $"/api/policies/{policy.PolicyId}/cancel-preview");
        Assert.NotNull(preview);
        Assert.False(preview!.CanCancelDirectly);
        Assert.Contains("پرداخت ثبت‌شده دارد", preview.Blocker);
        Assert.Equal(collected, preview.Collected);
        Assert.Equal(expectedElapsedMonths, preview.ElapsedMonths);
        Assert.Equal(expectedTotalMonths, preview.TotalMonths);
        Assert.Equal(expectedElapsedPremium, preview.ElapsedPremium);
        Assert.Equal(expectedDebt, preview.ReceivableDebt);

        // Direct cancel must still refuse a paid policy; only the CancelPolicy endorsement may proceed.
        var direct = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/cancel", new { reason = "تلاش برای ابطال مستقیم" });
        Assert.Equal(HttpStatusCode.BadRequest, direct.StatusCode);
        Assert.Contains("پرداخت ثبت‌شده دارد", await direct.Content.ReadAsStringAsync());

        await using var verify = TestDbContextFactory.Create(TestCollections.Api2);
        AgencyContext.Current = agencyId;
        Assert.Equal(0, await verify.CustomerReceivables.CountAsync(r => r.PolicyId == policy.PolicyId));
        Assert.Equal(PolicyStatus.Active,
            (await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.PolicyId)).Status);
    }

    [Fact]
    public async Task Cancel_endorsement_records_the_elapsed_coverage_share_as_an_open_receivable()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();
        var start = today.AddDays(-70);
        var policy = await CreateInstallmentPolicyAsync(client, lineId, null, start);
        var (installmentId, cashBoxId) = await PrepareActiveInstallmentPolicyAsync(client, agencyId, policy.PolicyId);

        const decimal collected = 500_000m;
        await RecordPaymentAsync(client, installmentId, cashBoxId, collected, today);
        var expectedDebt = CancellationDebtCalculator.Debt(
            10_000_000m, collected, start, start.AddYears(1), today);
        Assert.True(expectedDebt > 0m);

        var request = new CreateEndorsementRequest(
            EndorsementTypes.CancelPolicy, today, null, 0m, 0m, 0m, true,
            "انصراف مشتری از ادامهٔ بیمه‌نامه",
            RefundAmount: 0m, RefundPaidOn: today, RefundMethodType: "Cash");

        var previewResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/endorsements/preview", request);
        previewResponse.EnsureSuccessStatusCode();
        var preview = await previewResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();
        Assert.NotNull(preview);
        Assert.Equal(collected, preview!.Collected);
        Assert.Equal(expectedDebt, preview.ReceivableDebt);

        var saveResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/endorsements", request);
        saveResponse.EnsureSuccessStatusCode();
        var saved = await saveResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();
        Assert.NotNull(saved);
        Assert.NotEqual(Guid.Empty, saved!.Id);
        Assert.Equal(expectedDebt, saved.ReceivableDebt);

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var row = await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.PolicyId);
            Assert.Equal(PolicyStatus.Cancelled, row.Status);
            Assert.Contains("ابطال با الحاقیه", row.CancellationReason);
            Assert.True(await verify.Endorsements.AsNoTracking().AnyAsync(e =>
                e.Id == saved.Id && e.PolicyId == policy.PolicyId && e.Type == EndorsementTypes.CancelPolicy));

            var receivable = await verify.CustomerReceivables.AsNoTracking()
                .SingleAsync(r => r.PolicyId == policy.PolicyId);
            Assert.Equal(policy.CustomerId, receivable.CustomerId);
            Assert.Equal(expectedDebt, receivable.Amount);
            Assert.Equal(CustomerReceivableStatus.Open, receivable.Status);
            Assert.Equal(today, receivable.IssuedOn);

            // A zero refund must not create a negative cash-out payment row.
            Assert.False(await verify.Payments.AsNoTracking().AnyAsync(p =>
                p.InstallmentIdHint == policy.PolicyId && p.Amount < 0m));
        }

        var file = await client.GetFromJsonAsync<CustomerFileDto>(
            $"/api/customers/{policy.CustomerId}/file");
        Assert.NotNull(file);
        var fromFile = Assert.Single(file!.Receivables, r => r.PolicyNumber == policy.PolicyNumber);
        Assert.Equal(expectedDebt, fromFile.Amount);
        Assert.Equal("Open", fromFile.Status);
    }

    [Fact]
    public async Task Cancel_endorsement_records_no_receivable_when_collected_exceeds_the_elapsed_share()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();
        var policy = await CreateInstallmentPolicyAsync(client, lineId, null, today);
        var (installmentId, cashBoxId) = await PrepareActiveInstallmentPolicyAsync(client, agencyId, policy.PolicyId);

        const decimal collected = 1_000_000m;
        await RecordPaymentAsync(client, installmentId, cashBoxId, collected, today);

        var request = new CreateEndorsementRequest(
            EndorsementTypes.CancelPolicy, today, null, 0m, 0m, 0m, true,
            "انصراف مشتری پس از پرداخت",
            RefundAmount: 0m, RefundPaidOn: today, RefundMethodType: "Cash");

        var previewResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/endorsements/preview", request);
        previewResponse.EnsureSuccessStatusCode();
        var preview = await previewResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();
        Assert.NotNull(preview);
        Assert.Equal(collected, preview!.Collected);
        Assert.True(preview.Collected > preview.ElapsedPremium);
        Assert.Equal(0m, preview.ReceivableDebt);

        var saveResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/endorsements", request);
        saveResponse.EnsureSuccessStatusCode();
        var saved = await saveResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();
        Assert.NotNull(saved);
        Assert.Equal(0m, saved!.ReceivableDebt);

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var row = await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.PolicyId);
            Assert.Equal(PolicyStatus.Cancelled, row.Status);
            Assert.False(await verify.CustomerReceivables.AsNoTracking()
                .AnyAsync(r => r.PolicyId == policy.PolicyId));
        }

        var file = await client.GetFromJsonAsync<CustomerFileDto>(
            $"/api/customers/{policy.CustomerId}/file");
        Assert.NotNull(file);
        Assert.DoesNotContain(file!.Receivables, r => r.PolicyNumber == policy.PolicyNumber);
    }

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

    private static async Task<MarketerDto> CreateMarketerWithRateAsync(
        HttpClient client, Guid lineId, decimal ratePercent)
    {
        var response = await client.PostAsJsonAsync(
            "/api/marketers", new CreateMarketerRequest("بازاریاب ابطال", "09121119999", null, "Independent", null));
        response.EnsureSuccessStatusCode();
        var marketer = await response.Content.ReadFromJsonAsync<MarketerDto>();

        (await client.PostAsJsonAsync(
            $"/api/marketers/{marketer!.Id}/rates",
            new SetMarketerRateRequest(lineId, ratePercent, IranClock.Today().AddDays(-15))))
            .EnsureSuccessStatusCode();

        return marketer;
    }

    private static async Task<(Guid InstallmentId, Guid CashBoxId)> PrepareActiveInstallmentPolicyAsync(
        HttpClient client, Guid agencyId, Guid policyId)
    {
        (await client.PostAsJsonAsync(
            $"/api/policies/{policyId}/schedule", new ScheduleRequest(0m, 3)))
            .EnsureSuccessStatusCode();

        await using var context = TestDbContextFactory.Create(TestCollections.Api2);
        AgencyContext.Current = agencyId;
        var policy = await context.Policies.SingleAsync(p => p.Id == policyId);
        policy.Status = PolicyStatus.Active;
        await context.SaveChangesAsync();

        var installmentId = await context.Installments.AsNoTracking()
            .Where(i => i.PolicyId == policyId).OrderBy(i => i.SeqNo).Select(i => i.Id).FirstAsync();
        var cashBoxId = await context.CashBoxes.AsNoTracking()
            .Where(c => c.IsActive).OrderBy(c => c.Id).Select(c => c.Id).FirstAsync();
        return (installmentId, cashBoxId);
    }

    private static async Task RecordPaymentAsync(
        HttpClient client, Guid installmentId, Guid cashBoxId, decimal amount, DateOnly paidOn)
    {
        var response = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            installmentId, amount, paidOn, "نقدی", null,
            MethodType: PaymentMethod.Cash, CashBoxId: cashBoxId));
        response.EnsureSuccessStatusCode();
    }

    private static async Task<CreatePolicyResultDto> CreateInstallmentPolicyAsync(
        HttpClient client, Guid lineId, Guid? marketerId, DateOnly issueDate)
    {
        var response = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-CAN-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری ابطال", null, null,
            Vehicle: new VehicleInput("۴۴د۴۴۴", null, null, null, null, null),
            Property: null,
            issueDate, issueDate, issueDate.AddYears(1),
            10_000_000m, 0m, marketerId, null, false));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;
    }
}

using Aqsat.Application.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Cheques;

/// <summary>GET /api/cheques — the unified view behind «همهٔ چک‌ها». Guarantee cheques (Collateral)
/// and cheques received toward a payment (PaymentCheque) live in two tables; this view must merge
/// both so nothing hides from «چک‌های پیشِ رو» / «چک‌های برگشتی». Status updates stay on the
/// per-source endpoints — PaymentCheque's bounce-driven reversal is the single unwind path.</summary>
[Collection(TestCollections.Api3)]
public class UnifiedChequesEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public UnifiedChequesEndpointTests(Api3Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Both_sources_appear_filtered_by_status_and_window_and_are_hidden_from_other_agencies()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        // RLS has a block predicate on CashBoxes — the seed context must act as agency A to insert.
        AgencyContext.Current = fixture.AgencyAId;
        var cashBox = new CashBox { AgencyId = fixture.AgencyAId, Name = "صندوق چک تست" };
        seedContext.CashBoxes.Add(cashBox);
        await seedContext.SaveChangesAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        // The "upcoming" filter compares against the real wall clock — anchor due dates to actual "now".
        var today = IranClock.Today();
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-UQ-{Guid.NewGuid():N}"[..16], lineId, null, "بیمه‌گذار چک واحد", null, null,
            Vehicle: new VehicleInput("۸۸ط۴۴۴", null, null, null, null, null), Property: null,
            today, today, today.AddYears(1), 9_000_000m, 0m, null, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        await client.PostAsJsonAsync($"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(0m, 3));

        // Source 1: a guarantee cheque registered on the collateral page.
        var collateralResponse = await client.PostAsJsonAsync("/api/collateral", new CreateCollateralRequest(
            policy.PolicyId.ToString(), "ChequeSayadi", "IR010203040506070809101112", null, "بانک ملی", 3_000_000m, today.AddDays(20)));
        collateralResponse.EnsureSuccessStatusCode();
        var collateral = await collateralResponse.Content.ReadFromJsonAsync<CollateralDto>();

        // Source 2: a cheque received while recording an installment payment.
        var installments = await client.GetFromJsonAsync<List<InstallmentWorklistRowDto>>(
            $"/api/installments?search={policy.PolicyNumber}");
        var installment = installments!.First(i => i.PolicyId == policy.PolicyId);
        var paymentResponse = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            installment.InstallmentId, 1_000_000m, today, "چک", null,
            MethodType: PaymentMethod.Cheque,
            Cheque: new ChequeDetailsRequest("654321", "بانک سپه", today.AddDays(25), "معرف تستی", cashBox.Id)));
        paymentResponse.EnsureSuccessStatusCode();

        var all = await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques");
        var collateralRow = all!.Single(r => r.Source == "Collateral" && r.Id == collateral!.Id);
        var paymentRow = all!.Single(r => r.Source == "Payment" && r.ChequeNumber == "654321");
        Assert.Equal(policy.PolicyNumber, collateralRow.PolicyNumber);
        Assert.Equal("IR010203040506070809101112", collateralRow.SayadId);
        Assert.Equal("معرف تستی", paymentRow.PresenterName);
        Assert.Equal(1_000_000m, paymentRow.Amount);
        Assert.Equal("Held", paymentRow.Status);

        // The upcoming window admits the collateral cheque (due in 20 days) but not the payment
        // cheque (due in 25) — a 22-day horizon must keep exactly the first.
        var narrowWindow = await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques?upcomingDays=22");
        Assert.Contains(narrowWindow!, r => r.Id == collateral!.Id && r.Source == "Collateral");
        Assert.DoesNotContain(narrowWindow!, r => r.Source == "Payment" && r.ChequeNumber == "654321");

        // Status filtering sees a bounced payment cheque — via the per-source endpoint, which is
        // also what drives the reversal.
        var bounce = await client.PutAsJsonAsync(
            $"/api/payment-cheques/{paymentRow.Id}/status", new UpdatePaymentChequeStatusRequest("Bounced"));
        Assert.Equal(HttpStatusCode.OK, bounce.StatusCode);

        var bounced = await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques?status=Bounced");
        Assert.Contains(bounced!, r => r.Id == paymentRow.Id && r.Source == "Payment");

        var held = await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques?status=Held");
        Assert.Contains(held!, r => r.Id == collateral!.Id);
        Assert.DoesNotContain(held!, r => r.Id == paymentRow.Id);

        // RLS: the same dual-agency user acting in agency B sees none of agency A's cheques.
        var clientB = _factory.CreateClient();
        var loginB = await clientB.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginB.EnsureSuccessStatusCode();
        var tokenB = (await loginB.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        clientB.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyBId.ToString());

        var agencyBRows = await clientB.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques");
        Assert.DoesNotContain(agencyBRows!, r => r.Id == collateral!.Id || r.Id == paymentRow.Id);
    }

    /// <summary>«عودت به مشتری» — the agency hands the cheque back. Distinct from Bounced (the bank
    /// refused it), but the money semantics are the same: the receipt it backed must be unwound, or
    /// the customer looks paid while physically holding the cheque again. Terminal once applied.</summary>
    [Fact]
    public async Task Returning_a_payment_cheque_unwinds_its_payment_and_a_collateral_cheque_can_be_returned_too()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        AgencyContext.Current = fixture.AgencyAId;
        var cashBox = new CashBox { AgencyId = fixture.AgencyAId, Name = "صندوق عودت چک" };
        seedContext.CashBoxes.Add(cashBox);
        await seedContext.SaveChangesAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-RT-{Guid.NewGuid():N}"[..16], lineId, null, "بیمه‌گذار عودت چک", null, null,
            Vehicle: new VehicleInput("۲۲س۲۲۲", null, null, null, null, null), Property: null,
            today, today, today.AddYears(1), 6_000_000m, 0m, null, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        await client.PostAsJsonAsync($"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(0m, 3));

        var beforePayment = await client.GetFromJsonAsync<List<InstallmentWorklistRowDto>>(
            $"/api/installments?search={policy.PolicyNumber}");
        var installment = beforePayment!.First(i => i.PolicyId == policy.PolicyId);

        var paymentResponse = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            installment.InstallmentId, 1_000_000m, today, "چک", null,
            MethodType: PaymentMethod.Cheque,
            Cheque: new ChequeDetailsRequest("999111", "بانک ملت", today.AddDays(10), "خود بیمه‌گذار", cashBox.Id)));
        paymentResponse.EnsureSuccessStatusCode();

        var paidRows = await client.GetFromJsonAsync<List<InstallmentWorklistRowDto>>(
            $"/api/installments?search={policy.PolicyNumber}");
        var paidInstallment = paidRows!.Single(i => i.InstallmentId == installment.InstallmentId);
        Assert.Equal(1_000_000m, paidInstallment.PaidAmount);
        Assert.Equal("Partial", paidInstallment.Status);

        var paymentCheque = (await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques"))!
            .Single(r => r.Source == "Payment" && r.ChequeNumber == "999111");

        var returned = await client.PutAsJsonAsync(
            $"/api/payment-cheques/{paymentCheque.Id}/status", new UpdatePaymentChequeStatusRequest("Returned"));
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);

        // The cheque is now the customer's again, so the installment must be owed in full.
        var afterReturn = await client.GetFromJsonAsync<List<InstallmentWorklistRowDto>>(
            $"/api/installments?search={policy.PolicyNumber}");
        var reopened = afterReturn!.Single(i => i.InstallmentId == installment.InstallmentId);
        Assert.Equal(0m, reopened.PaidAmount);
        Assert.Equal("Unpaid", reopened.Status);

        var returnedRows = await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques?status=Returned");
        Assert.Contains(returnedRows!, r => r.Id == paymentCheque.Id && r.Source == "Payment");

        // Terminal — a second change must not resurrect a cheque whose payment is gone.
        var again = await client.PutAsJsonAsync(
            $"/api/payment-cheques/{paymentCheque.Id}/status", new UpdatePaymentChequeStatusRequest("Cleared"));
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        // A guarantee cheque has no payment behind it, but the same status exists so collateral
        // can be handed back without abusing Bounced (which is a bank event).
        var collateralResponse = await client.PostAsJsonAsync("/api/collateral", new CreateCollateralRequest(
            policy.PolicyId.ToString(), "ChequeSayadi", "IR990203040506070809101112", null, "بانک ملی", 2_000_000m, today.AddDays(15)));
        collateralResponse.EnsureSuccessStatusCode();
        var collateral = await collateralResponse.Content.ReadFromJsonAsync<CollateralDto>();

        var collateralReturned = await client.PutAsJsonAsync(
            $"/api/collateral/{collateral!.Id}/status", new UpdateCollateralStatusRequest("Returned"));
        Assert.Equal(HttpStatusCode.OK, collateralReturned.StatusCode);
        Assert.DoesNotContain(
            (await client.GetFromJsonAsync<List<UnifiedChequeRowDto>>("/api/cheques?upcomingDays=30"))!,
            r => r.Id == collateral.Id);
    }

    /// <summary>GET /api/cheques/{id} — the slide-over's own data source (AGENTS.md §1.4): the row
    /// plus its history, read from the single append-only audit table rather than a second history
    /// table. An unknown id is a real 404, never an empty panel that reads like "nothing happened".</summary>
    [Fact]
    public async Task Detail_returns_the_row_with_its_audit_timeline_and_404_for_an_unknown_id()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        AgencyContext.Current = fixture.AgencyAId;

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-QV-{Guid.NewGuid():N}"[..16], lineId, null, "بیمه‌گذار نمای سریع", null, null,
            Vehicle: new VehicleInput("۷۷ب۷۷۷", null, null, null, null, null), Property: null,
            today, today, today.AddYears(1), 5_000_000m, 0m, null, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        var collateralResponse = await client.PostAsJsonAsync("/api/collateral", new CreateCollateralRequest(
            policy!.PolicyId.ToString(), "ChequeSayadi", "IR770203040506070809101112", null, "بانک تجارت", 1_500_000m, today.AddDays(12)));
        collateralResponse.EnsureSuccessStatusCode();
        var collateral = await collateralResponse.Content.ReadFromJsonAsync<CollateralDto>();

        // A status change is what writes the first audit row for the cheque's own EntityId.
        var moved = await client.PutAsJsonAsync(
            $"/api/collateral/{collateral!.Id}/status", new UpdateCollateralStatusRequest("AtBank"));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var detail = await client.GetFromJsonAsync<ChequeDetailDto>(
            $"/api/cheques/{collateral.Id}?source=Collateral");
        Assert.NotNull(detail);
        Assert.Equal(collateral.Id, detail!.Cheque.Id);
        Assert.Equal("Collateral", detail.Cheque.Source);
        Assert.Equal("AtBank", detail.Cheque.Status);
        Assert.Equal(1_500_000m, detail.Cheque.Amount);
        Assert.NotEmpty(detail.Timeline);

        var missing = await client.GetAsync($"/api/cheques/{Guid.NewGuid()}?source=Collateral");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}

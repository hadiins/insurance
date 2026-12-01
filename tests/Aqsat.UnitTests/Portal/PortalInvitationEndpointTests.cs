using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.ApiIr;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Portal;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aqsat.UnitTests.Portal;

/// <summary>
/// The customer-portal invitation flow (docs/CUSTOMER-PORTAL-SPEC.md §3, owner decision
/// 2026-10-13 change 1): issuing a plain link is gated on the agency's portal switch and any
/// still-active LEGACY Pending link, settles the new link at zero from creation (status only —
/// the inquiry is funded by the agency's pre-bought verification credits), fires both api.ir
/// credit inquiries at issue time and stores a standalone report; a rejected run stays retryable
/// through the operator's retry endpoint. The public token lookup resolves the agency through
/// fn_PortalInvitationAgency and reads through RLS. The old /pay path (a customer-owed fee) is
/// only reachable through directly-seeded LEGACY Pending rows — exercised here against the Mock
/// gateway behind the platform kill switch. Every failure answers with a Persian reason — never a
/// silent empty result.
/// </summary>
[Collection(TestCollections.Api3)]
public class PortalInvitationEndpointTests : IClassFixture<Api3Factory>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly StubApiIrClient _apiIr = new();

    public PortalInvitationEndpointTests(Api3Factory factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IApiIrClient>();
                services.AddSingleton<IApiIrClient>(_apiIr);
            });
        });
    }

    private async Task<(HttpClient Client, DevSeeder.SeededAuthFixture Fixture, Guid CustomerId)> SetupAgencyCustomerAsync(
        bool portalEnabled = true, string? mobile = "09123334444", string? nationalId = "0072345453")
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);

        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        var customer = new Aqsat.Domain.Customer
        {
            AgencyId = fixture.AgencyAId,
            ExternalCode = $"EXT-{Guid.NewGuid():N}"[..20],
            FullName = "مشتری پورتال",
            Mobile = mobile,
            NationalId = nationalId,
        };
        seedContext.Customers.Add(customer);

        if (portalEnabled)
        {
            seedContext.OrgSettings.Add(new Aqsat.Domain.OrgSettings
            {
                OrganizationId = fixture.AgencyAId,
                CustomerPortalEnabled = true,
                PortalInvitationTtlHours = 48,
            });
        }

        // The inquiry fee is an owner-account concern — it lives on PlatformPaymentSettings, not
        // OrgSettings (owner decision 2026-09-01), so the fixture seeds it there.
        var platformPayment = await seedContext.PlatformPaymentSettings.FirstOrDefaultAsync();
        if (platformPayment is null)
        {
            platformPayment = new Aqsat.Domain.PlatformPaymentSettings();
            seedContext.PlatformPaymentSettings.Add(platformPayment);
        }
        platformPayment.InquiryFeeToman = 40_000m;
        await seedContext.SaveChangesAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        return (client, fixture, customer.Id);
    }

    private static async Task<Guid> CreateInvitationDirectAsync(
        Guid agencyId, Guid customerId, decimal fee, TimeSpan ttl)
    {
        await using var context = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = agencyId;
        var invitation = new Aqsat.Domain.CustomerPortalInvitation
        {
            AgencyId = agencyId,
            CustomerId = customerId,
            Token = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_'),
            InquiryFeeToman = fee,
            // A LEGACY Pending row — the only kind the old /pay path still serves. Status must be
            // set explicitly: default(PortalInvitationStatus) = 0 is not a defined enum value,
            // and the lazy Pending→Expired flip (and the pay path) key off Pending.
            Status = Aqsat.Domain.Enums.PortalInvitationStatus.Pending,
            Stage = Aqsat.Domain.Enums.PolicyVerificationStage.FeePaid,
            CreatedByUserId = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.Add(ttl),
        };
        context.CustomerPortalInvitations.Add(invitation);
        // The service writes this in the same SaveChanges — direct creation must mirror it or the
        // anonymous token lookup cannot resolve the agency.
        context.PortalInvitationTokenIndex.Add(new Aqsat.Domain.PortalInvitationTokenIndex
        {
            AgencyId = agencyId,
            Token = invitation.Token,
            InvitationId = invitation.Id,
        });
        await context.SaveChangesAsync();
        return invitation.Id;
    }

    [Fact]
    public async Task Issuing_a_link_is_refused_while_the_agency_portal_is_disabled()
    {
        var (client, _, customerId) = await SetupAgencyCustomerAsync(portalEnabled: false);

        var response = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("پورتال مشتری", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Issuing_creates_a_free_paid_status_link_with_a_valid_ttl_and_token()
    {
        var (client, _, customerId) = await SetupAgencyCustomerAsync();

        var response = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));
        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<PortalInvitationDto>();

        // Owner decision 2026-10-13 change 1 — a plain link is settled at zero from creation: it
        // carries status only; the inquiry is funded by the agency's pre-bought credits.
        Assert.Equal("Paid", dto!.Status);
        Assert.Equal(0m, dto.InquiryFeeToman);
        Assert.True(dto.ExpiresAtUtc > DateTimeOffset.UtcNow.AddHours(47));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", dto.Token);
    }

    [Fact]
    public async Task A_link_is_refused_only_while_a_legacy_pending_link_is_still_active()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync();

        // Legacy rows from before owner decision 2026-10-13 change 1 stay Pending — while one
        // exists, issuing is refused (the old one-active-link rule).
        await CreateInvitationDirectAsync(fixture.AgencyAId, customerId, 40_000m, TimeSpan.FromHours(48));

        var second = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));

        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("لینک فعال", await second.Content.ReadAsStringAsync());

        // Once the legacy row is no longer Pending, a new free link issues normally.
        await using var context = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        await context.CustomerPortalInvitations
            .Where(i => i.CustomerId == customerId)
            .ExecuteUpdateAsync(s => s.SetProperty(
                i => i.Status, Aqsat.Domain.Enums.PortalInvitationStatus.Expired));

        var third = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));
        Assert.Equal(HttpStatusCode.Created, third.StatusCode);
    }

    [Fact]
    public async Task The_public_lookup_returns_fee_and_status_and_never_the_customers_data()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync();
        var created = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));
        var dto = await created.Content.ReadFromJsonAsync<PortalInvitationDto>();

        // Anonymous — no token, no org header: the URL token is the only credential.
        var publicClient = _factory.CreateClient();
        var info = await publicClient.GetFromJsonAsync<PublicPortalInfoDto>($"/api/portal/{dto!.Token}");

        Assert.Equal(0m, info!.FeeToman); // free status link (owner decision 2026-10-13 change 1)
        Assert.Equal("Paid", info.Status);
        var body = await publicClient.GetStringAsync($"/api/portal/{dto.Token}");
        Assert.DoesNotContain("09123334444", body);
        Assert.DoesNotContain(fixture.AgencyAId.ToString(), body);
    }

    [Fact]
    public async Task An_unknown_token_is_a_404_with_a_persian_reason()
    {
        var publicClient = _factory.CreateClient();

        var response = await publicClient.GetAsync("/api/portal/definitely-not-a-real-token-value-xxx");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("لینک", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Paying_a_legacy_pending_link_marks_it_paid_and_a_second_attempt_is_refused()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync();

        // New-style links are settled at zero from creation (owner decision 2026-10-13 change 1),
        // so the /pay path is exercised through a LEGACY Pending row — the only kind it serves.
        await CreateInvitationDirectAsync(fixture.AgencyAId, customerId, 40_000m, TimeSpan.FromHours(48));
        await using var linkContext = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        var token = await linkContext.CustomerPortalInvitations.AsNoTracking()
            .Where(i => i.CustomerId == customerId)
            .Select(i => i.Token)
            .FirstAsync();

        // Platform kill switch ON with the Mock provider — the owner panel's normal dev setup.
        await using var platformContext = TestDbContextFactory.Create(TestCollections.Api3);
        var platformSettings = await platformContext.PlatformPaymentSettings.FirstOrDefaultAsync();
        if (platformSettings is null)
        {
            platformSettings = new Aqsat.Domain.PlatformPaymentSettings();
            platformContext.PlatformPaymentSettings.Add(platformSettings);
        }
        platformSettings.Provider = Aqsat.Domain.Enums.PaymentProvider.Mock;
        platformSettings.Enabled = true;
        await platformContext.SaveChangesAsync();

        var publicClient = _factory.CreateClient();
        var pay = await publicClient.PostAsync($"/api/portal/{token}/pay", null);
        pay.EnsureSuccessStatusCode();
        var result = await pay.Content.ReadFromJsonAsync<PublicPortalPayResultDto>();
        Assert.Equal(40_000m, result!.PaidAmountToman);

        await using var verify = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        var row = await verify.CustomerPortalInvitations.AsNoTracking()
            .SingleAsync(i => i.Token == token);
        Assert.Equal(Aqsat.Domain.Enums.PortalInvitationStatus.Paid, row.Status);
        Assert.NotNull(row.PaidAtUtc);
        Assert.Equal(40_000m, row.PaidAmountToman);

        var second = await publicClient.PostAsync($"/api/portal/{token}/pay", null);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }

    [Fact]
    public async Task Paying_is_refused_while_the_platform_payment_switch_is_off()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync();

        // A legacy Pending link — a new-style link is already settled at zero, so /pay refuses it
        // («قبلاً پرداخت شده») before the platform switch is even consulted.
        await CreateInvitationDirectAsync(fixture.AgencyAId, customerId, 40_000m, TimeSpan.FromHours(48));
        await using var linkContext = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        var token = await linkContext.CustomerPortalInvitations.AsNoTracking()
            .Where(i => i.CustomerId == customerId)
            .Select(i => i.Token)
            .FirstAsync();

        await using var platformContext = TestDbContextFactory.Create(TestCollections.Api3);
        await platformContext.Database.ExecuteSqlRawAsync(
            "IF EXISTS (SELECT 1 FROM PlatformPaymentSettings) UPDATE PlatformPaymentSettings SET Enabled = 0");

        var publicClient = _factory.CreateClient();
        var pay = await publicClient.PostAsync($"/api/portal/{token}/pay", null);

        Assert.Equal(HttpStatusCode.BadRequest, pay.StatusCode);
    }

    [Fact]
    public async Task An_expired_link_flips_to_expired_on_access_and_payment_is_refused()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync(portalEnabled: true);
        await CreateInvitationDirectAsync(fixture.AgencyAId, customerId, 10_000m, TimeSpan.FromHours(-1));

        await using var context = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        var token = await context.CustomerPortalInvitations.AsNoTracking()
            .Where(i => i.CustomerId == customerId)
            .Select(i => i.Token)
            .FirstAsync();

        var publicClient = _factory.CreateClient();
        var info = await publicClient.GetFromJsonAsync<PublicPortalInfoDto>($"/api/portal/{token}");
        Assert.Equal("Expired", info!.Status);

        var pay = await publicClient.PostAsync($"/api/portal/{token}/pay", null);
        Assert.Equal(HttpStatusCode.BadRequest, pay.StatusCode);
    }

    [Fact]
    public async Task A_customer_without_a_mobile_number_cannot_be_sent_a_link()
    {
        var (client, _, customerId) = await SetupAgencyCustomerAsync(mobile: null);

        var response = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("همراه", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_customer_without_a_national_id_cannot_be_sent_a_link()
    {
        var (client, _, customerId) = await SetupAgencyCustomerAsync(nationalId: null);

        var response = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("کد ملی", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_agency_operator_cannot_see_another_agencys_invitations()
    {
        var (clientA, fixture, customerId) = await SetupAgencyCustomerAsync();
        await clientA.PostAsJsonAsync("/api/portal/invitations", new CreatePortalInvitationRequest(customerId));

        // Operator B — the fixture's dual-agency user acting in agency B (Staff role there), an
        // org the invitation's agency A rows must be invisible to.
        var clientB = _factory.CreateClient();
        var loginB = await clientB.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginB.EnsureSuccessStatusCode();
        var tokenB = (await loginB.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        clientB.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyBId.ToString());

        var listB = await clientB.GetAsync($"/api/portal/invitations/customer/{customerId}");
        // Rule 11/17 — a foreign CustomerId must surface as not-found, not as "no invitations":
        // RLS silently returns zero rows for another agency's customer, which reads exactly like
        // "this customer has never been invited".
        Assert.Equal(HttpStatusCode.NotFound, listB.StatusCode);
    }

    [Fact]
    public async Task An_unauthenticated_caller_cannot_issue_links()
    {
        var anonymous = _factory.CreateClient();

        var response = await anonymous.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Issuing_a_plain_link_runs_both_inquiries_and_stores_a_standalone_report()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync();

        // Owner decision 2026-10-13 change 1 — the inquiries fire at ISSUE time (funded by the
        // agency's pre-bought credits), not behind a payment hop.
        var created = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));
        created.EnsureSuccessStatusCode();
        var dto = await created.Content.ReadFromJsonAsync<PortalInvitationDto>();
        Assert.Equal(2, _apiIr.CreditCalls);

        // A standalone report: no policy, scoped to the agency, marked retrievable by the operator.
        await using var verify = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = fixture.AgencyAId;
        var report = await verify.CreditReports.AsNoTracking().SingleAsync(r => r.CustomerId == customerId);
        Assert.Null(report.PolicyId);
        Assert.True(report.RawSuccess);
        Assert.Equal(2, report.ChequeCount);
        Assert.Equal(10_000m, report.ChequeSumAmountToman); // 100,000 rial → toman (rule 19)

        var invitation = await verify.CustomerPortalInvitations.AsNoTracking().SingleAsync(i => i.Token == dto!.Token);
        Assert.Equal(Aqsat.Domain.Enums.PolicyVerificationStage.ReportReady, invitation.Stage);
        Assert.Equal(Aqsat.Domain.Enums.PortalInvitationStatus.Paid, invitation.Status);
        Assert.Equal(0m, invitation.InquiryFeeToman);

        // The audit row for a standalone inquiry carries no policy (the PayAsync Guid.Empty
        // precedent) — the same-transaction record of what was queried and when.
        var audit = await verify.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.EntityType == nameof(Aqsat.Domain.CreditReport) && a.EntityId == report.Id);
        Assert.Equal(Guid.Empty, audit.PolicyId);
        Assert.Contains("استعلام اعتباری", audit.Description);

        // The public page never shows a stage for a plain link — the customer's view is unchanged.
        var publicClient = _factory.CreateClient();
        var info = await publicClient.GetFromJsonAsync<PublicPortalInfoDto>($"/api/portal/{dto!.Token}");
        Assert.Equal("Paid", info!.Status);
        Assert.Null(info.Stage);
    }

    [Fact]
    public async Task A_failed_standalone_inquiry_stays_FeePaid_and_the_operator_retry_recovers_it()
    {
        var (client, _, customerId) = await SetupAgencyCustomerAsync();

        // The inquiries run at ISSUE time now — a rejected run must not fail the issue itself.
        _apiIr.RejectCalls = true;
        var created = await client.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));
        created.EnsureSuccessStatusCode();
        var dto = await created.Content.ReadFromJsonAsync<PortalInvitationDto>();
        Assert.Equal("FeePaid", dto!.Stage); // settled at zero, but the inquiry run failed

        var beforeRetry = await client.GetFromJsonAsync<CustomerCreditReportDto>(
            $"/api/portal/invitations/customer/{customerId}/credit-report");
        Assert.Null(beforeRetry!.Report);
        Assert.Equal(dto.Id, beforeRetry.FailedStandaloneInvitationId); // the retry target

        _apiIr.RejectCalls = false;
        var retry = await client.PostAsync($"/api/portal/invitations/{dto.Id}/retry-inquiries", null);
        retry.EnsureSuccessStatusCode();
        var after = await retry.Content.ReadFromJsonAsync<CustomerCreditReportDto>();
        Assert.NotNull(after!.Report);
        Assert.True(after.IsReusableForIssuance);
        Assert.NotNull(after.ValidUntilUtc);
        Assert.Null(after.FailedStandaloneInvitationId);
    }

    [Fact]
    public async Task The_customer_credit_report_read_distinguishes_fresh_stale_and_missing()
    {
        var (client, fixture, customerId) = await SetupAgencyCustomerAsync();

        // No report at all.
        var none = await client.GetFromJsonAsync<CustomerCreditReportDto>(
            $"/api/portal/invitations/customer/{customerId}/credit-report");
        Assert.Null(none!.Report);
        Assert.False(none.IsReusableForIssuance);
        Assert.Null(none.ValidUntilUtc);

        // A stale report (outside the 30-day window) is visible but not reusable.
        await SeedStandaloneReportAsync(fixture.AgencyAId, customerId, rawSuccess: true,
            retrievedAtUtc: DateTimeOffset.UtcNow - PolicyVerificationService.ReportReuseWindow - TimeSpan.FromDays(2));
        var stale = await client.GetFromJsonAsync<CustomerCreditReportDto>(
            $"/api/portal/invitations/customer/{customerId}/credit-report");
        Assert.NotNull(stale!.Report);
        Assert.False(stale.IsReusableForIssuance);

        // A fresh one flips the flag on.
        await SeedStandaloneReportAsync(fixture.AgencyAId, customerId, rawSuccess: true,
            retrievedAtUtc: DateTimeOffset.UtcNow.AddHours(-3));
        var fresh = await client.GetFromJsonAsync<CustomerCreditReportDto>(
            $"/api/portal/invitations/customer/{customerId}/credit-report");
        Assert.True(fresh!.IsReusableForIssuance);
    }

    [Fact]
    public async Task Another_agency_cannot_read_a_foreign_customers_report_or_retry_its_links()
    {
        var (clientA, fixture, customerId) = await SetupAgencyCustomerAsync();
        var created = await clientA.PostAsJsonAsync("/api/portal/invitations",
            new CreatePortalInvitationRequest(customerId));
        var dto = await created.Content.ReadFromJsonAsync<PortalInvitationDto>();

        // Operator B — the fixture's dual-agency user acting in agency B (Staff role there).
        var clientB = _factory.CreateClient();
        var loginB = await clientB.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginB.EnsureSuccessStatusCode();
        var tokenB = (await loginB.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        clientB.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyBId.ToString());

        var report = await clientB.GetAsync($"/api/portal/invitations/customer/{customerId}/credit-report");
        Assert.Equal(HttpStatusCode.NotFound, report.StatusCode);

        var retry = await clientB.PostAsync($"/api/portal/invitations/{dto!.Id}/retry-inquiries", null);
        Assert.Equal(HttpStatusCode.NotFound, retry.StatusCode);
    }

    /// <summary>Directly seeds a standalone credit report — the state a completed plain-link
    /// inquiry leaves behind, without driving the payment hop. RLS hides the customer without the
    /// scope set first, so the agency id comes in from the caller.</summary>
    private static async Task SeedStandaloneReportAsync(
        Guid agencyId, Guid customerId, bool rawSuccess, DateTimeOffset retrievedAtUtc)
    {
        await using var context = TestDbContextFactory.Create(TestCollections.Api3);
        Aqsat.Infrastructure.Persistence.AgencyContext.Current = agencyId;
        context.CreditReports.Add(new Aqsat.Domain.CreditReport
        {
            AgencyId = agencyId,
            CustomerId = customerId,
            PolicyId = null,
            ChequeCount = 1,
            RawSuccess = rawSuccess,
            RetrievedAtUtc = retrievedAtUtc,
        });
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Deterministic, offline api.ir answers for the two credit services — the same pattern as
    /// PolicyVerificationEndpointTests' stub, kept local so each file reads standalone.
    /// </summary>
    private sealed class StubApiIrClient : IApiIrClient
    {
        // Rial amounts (rule 19) — the service converts to toman on storage.
        public Aqsat.Application.ApiIr.UnpaidChequeResult? UnpaidCheque { get; set; } = new(2, 100_000m, 40_000m);
        public Aqsat.Application.ApiIr.ActiveLoansResult? ActiveLoans { get; set; } = new(1, 20_000m, 5_000m, null, null, null, null);
        public bool RejectCalls { get; set; }
        public int CreditCalls { get; private set; }

        public Task<Aqsat.Application.ApiIr.UnpaidChequeResult?> UnpaidChequeAsync(string nationalCode, Guid agencyId, CancellationToken ct = default)
        {
            CreditCalls++;
            return Task.FromResult(RejectCalls ? null : UnpaidCheque);
        }

        public Task<Aqsat.Application.ApiIr.ActiveLoansResult?> ActiveLoansAsync(string nationalCode, Guid agencyId, CancellationToken ct = default)
        {
            CreditCalls++;
            return Task.FromResult(RejectCalls ? null : ActiveLoans);
        }

        public Task<bool?> IsHolidayAsync(DateOnly date, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult<bool?>(null);

        public Task<string?> ChequeColorAsync(string sayadId, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<bool> SendSmsAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> SmsOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult(true);
    }
}

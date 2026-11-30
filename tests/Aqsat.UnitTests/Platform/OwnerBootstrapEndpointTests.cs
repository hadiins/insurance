using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Aqsat.UnitTests.Platform;

/// <summary>docs/UPDATE-SYSTEM.md rule 1: the owner account belongs to a real Headquarters
/// organization, never any agency — and this endpoint is a true one-time bootstrap: a second call
/// after an owner already exists must be refused, not create a second owner.</summary>
[Collection("WebApplicationFactory")]
public class OwnerBootstrapEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string TestSecret = "test-owner-secret";
    private const string OwnerRoleName = "مالک نرم‌افزار";
    private readonly WebApplicationFactory<Program> _factory;

    public OwnerBootstrapEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?> { ["Platform:BootstrapSecret"] = TestSecret });
            });
        });
    }

    [Fact]
    public async Task Wrong_secret_is_rejected_and_correct_secret_creates_a_working_owner_login()
    {
        await using var seedContext = TestDbContextFactory.Create();
        var client = _factory.CreateClient();

        var uniqueTag = Guid.NewGuid().ToString("N")[..8];
        var mobile = $"0912{uniqueTag[..7]}";

        // Order-independent regardless of whether some other test in this shared dev database has
        // already bootstrapped an owner — a wrong secret is always rejected.
        var wrongSecretResponse = await client.PostAsJsonAsync(
            "/api/platform/bootstrap-owner", new BootstrapOwnerRequest("wrong-secret", "مالک آزمایشی", mobile, "Owner-Pass1"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongSecretResponse.StatusCode);

        // The rejected attempt is a security signal, not just a log line — the owner's dashboard
        // feed must carry it (keyed by this test's unique mobile to stay isolated in the shared DB).
        var suspiciousEvent = await seedContext.SecurityEvents.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Mobile == mobile && e.Type == SecurityEventType.SuspiciousActivity);
        Assert.NotNull(suspiciousEvent);
        Assert.Equal(SecuritySeverity.Warning, suspiciousEvent.Severity);

        var statusBefore = await client.GetFromJsonAsync<BootstrapStatusDto>("/api/platform/bootstrap-owner/status");
        Assert.NotNull(statusBefore);

        // The seeded fixture always contains a platform owner now, so a plain "some owner exists"
        // run would never reach the success path. Strip the owner state instead of returning early:
        // this test must cover wrong-secret AND successful bootstrap regardless of test order.
        await ResetOwnerBootstrapStateAsync();

        var statusAfterReset = await client.GetFromJsonAsync<BootstrapStatusDto>("/api/platform/bootstrap-owner/status");
        Assert.True(statusAfterReset!.Available);

        var response = await client.PostAsJsonAsync(
            "/api/platform/bootstrap-owner", new BootstrapOwnerRequest(TestSecret, "مالک آزمایشی", mobile, "Owner-Pass1"));
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.False(string.IsNullOrWhiteSpace(login!.Token));

        // The freshly minted token actually works and carries Platform.Owner.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/auth/me");
        Assert.Contains("Platform.Owner", me!.Permissions);

        var statusAfter = await client.GetFromJsonAsync<BootstrapStatusDto>("/api/platform/bootstrap-owner/status");
        Assert.False(statusAfter!.Available);

        var secondAttempt = await client.PostAsJsonAsync(
            "/api/platform/bootstrap-owner", new BootstrapOwnerRequest(TestSecret, "مالک دوم", $"0913{uniqueTag[..7]}", "Owner-Pass2"));
        Assert.Equal(HttpStatusCode.Conflict, secondAttempt.StatusCode);
    }

    /// <summary>Regression for the 2026-09-19 production failure: on a genuinely fresh install
    /// (no role holding Platform.Owner yet) the bootstrap must create the role itself. The old
    /// code set the scalar FK `RoleId = ownerRole.Id` on an UNSAVED role whose server-generated
    /// Id (NEWSEQUENTIALID) doesn't exist yet — EF saw no dependency, ordered the RolePermissions
    /// INSERT before Roles, and SQL threw FK_RolePermissions_Roles_RoleId (error 547). Both tests
    /// strip owner state first, so neither depends on test order or on a previous run; this one
    /// additionally pins that the bootstrap mints «مالک نرم‌افزار» itself rather than reusing a
    /// fixture role. Test-database-only physical deletes are safe: the suite wipes its tables on
    /// every run anyway.</summary>
    [Fact]
    public async Task Bootstrap_creates_owner_role_itself_on_a_fresh_install()
    {
        await ResetOwnerBootstrapStateAsync();

        var client = _factory.CreateClient();
        var uniqueTag = Guid.NewGuid().ToString("N")[..8];
        var mobile = $"0914{uniqueTag[..7]}";

        // Before the fix this returned 500 (FK violation on RolePermissions).
        var response = await client.PostAsJsonAsync(
            "/api/platform/bootstrap-owner", new BootstrapOwnerRequest(TestSecret, "مالک نصب تازه", mobile, "Owner-Pass1"));
        response.EnsureSuccessStatusCode();

        await using var verify = TestDbContextFactory.Create();
        var ownerRole = await verify.Roles.AsNoTracking()
            .Include(r => r.RolePermissions)
            .FirstOrDefaultAsync(r => r.Name == OwnerRoleName);
        Assert.NotNull(ownerRole);
        Assert.True(ownerRole!.IsSystemRole);
        Assert.Contains(ownerRole.RolePermissions, p => p.Permission == Permissions.PlatformOwner);

        // The minted token carries Platform.Owner — the whole point of the bootstrap.
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.False(string.IsNullOrWhiteSpace(login!.Token));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/auth/me");
        Assert.Contains("Platform.Owner", me!.Permissions);
    }

    /// <summary>Simulates a fresh install in the shared test database: no role holding
    /// Platform.Owner remains reachable. The canonical «مالک نرم‌افزار» role is physically removed
    /// (Roles.Name is UNIQUELY indexed, deleted rows included, so the bootstrap could otherwise not
    /// insert it); any other test-minted Owner-xxxxxx role is only soft-deleted because the
    /// bootstrap reuses ANY system role holding that permission. Used by both tests so neither
    /// depends on run order.</summary>
    private static async Task ResetOwnerBootstrapStateAsync()
    {
        await using var setup = TestDbContextFactory.Create();

        var ownerRoles = await setup.Roles
            .Include(r => r.RolePermissions)
            .Where(r => r.Name == OwnerRoleName
                || r.RolePermissions.Any(p => p.Permission == Permissions.PlatformOwner && !p.IsDeleted))
            .ToListAsync();

        // Deleting a role requires every dependent membership gone (UserOrgRole.RoleId is a
        // required FK), and removing them also makes the soft-deleted roles unreachable.
        // Test-database-only physical deletes are safe — the suite wipes its tables every run.
        var roleIds = ownerRoles.Select(r => r.Id).ToList();
        setup.UserOrgRoles.RemoveRange(
            await setup.UserOrgRoles.Where(m => roleIds.Contains(m.RoleId)).ToListAsync());

        foreach (var role in ownerRoles.Where(r => r.Name == OwnerRoleName))
        {
            setup.RolePermissions.RemoveRange(role.RolePermissions);
            setup.Roles.Remove(role);
        }

        foreach (var role in ownerRoles.Where(r => r.Name != OwnerRoleName))
        {
            role.IsDeleted = true;
            role.DeletedAt = DateTimeOffset.UtcNow;
        }

        await setup.SaveChangesAsync();
    }

    private sealed record BootstrapStatusDto(bool Available);
}

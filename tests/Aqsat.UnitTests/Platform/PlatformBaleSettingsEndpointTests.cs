using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Domain;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Platform;

/// <summary>The owner's Bale settings panel accepts only an HTTPS public base URL — Bale's
/// setWebhook rejects http:// with "url: must use https protocol", so saving an http URL here
/// must fail immediately instead of surfacing later when an agency tries to enable its bot.</summary>
[Collection(TestCollections.Api1)]
public class PlatformBaleSettingsEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public PlatformBaleSettingsEndpointTests(Api1Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Http_public_base_url_is_rejected_and_https_url_is_stored_without_trailing_slash()
    {
        await ClearBaleSettingsAsync();
        try
        {
            var client = await CreateOwnerClientAsync();

            var httpResponse = await client.PutAsJsonAsync(
                "/api/platform/bale/settings",
                new UpdatePlatformBaleSettingsRequest("http://ins2.runasp.net"));
            Assert.Equal(HttpStatusCode.BadRequest, httpResponse.StatusCode);
            Assert.Contains("https", await httpResponse.Content.ReadAsStringAsync());

            var httpsResponse = await client.PutAsJsonAsync(
                "/api/platform/bale/settings",
                new UpdatePlatformBaleSettingsRequest("https://ins2.runasp.net/"));
            httpsResponse.EnsureSuccessStatusCode();
            var saved = await httpsResponse.Content.ReadFromJsonAsync<PlatformBaleSettingsDto>();
            Assert.Equal("https://ins2.runasp.net", saved!.ApiPublicBaseUrl);
        }
        finally
        {
            await ClearBaleSettingsAsync();
        }
    }

    private static async Task ClearBaleSettingsAsync()
    {
        await using var context = TestDbContextFactory.Create(TestCollections.Api1);
        await context.Database.ExecuteSqlRawAsync("DELETE FROM PlatformBaleSettings");
    }

    private async Task<HttpClient> CreateOwnerClientAsync()
    {
        await using var context = TestDbContextFactory.Create(TestCollections.Api1);
        var hq = new Organization { Level = Domain.Enums.OrganizationLevel.Headquarters, Code = $"HQ-{Guid.NewGuid():N}"[..10], Name = "دفتر مرکزی آزمایشی", IsActive = true };
        context.Organizations.Add(hq);
        await context.SaveChangesAsync();

        var ownerRole = new Role { Name = $"Owner-{Guid.NewGuid():N}"[..12], IsSystemRole = true };
        context.Roles.Add(ownerRole);
        await context.SaveChangesAsync();
        context.RolePermissions.Add(new RolePermission { RoleId = ownerRole.Id, Permission = Permissions.PlatformOwner });
        await context.SaveChangesAsync();

        var hasher = new Aqsat.Infrastructure.Security.PasswordHasher();
        var mobile = $"0914{Guid.NewGuid():N}"[..11];
        var user = new AppUser { FullName = "مالک تستی", Mobile = mobile, PasswordHash = hasher.Hash(DevSeeder.SeededUserPassword), IsActive = true };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        context.UserOrgRoles.Add(new UserOrgRole { UserId = user.Id, OrganizationId = hq.Id, RoleId = ownerRole.Id });
        await context.SaveChangesAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(mobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", hq.Id.ToString());
        return client;
    }
}

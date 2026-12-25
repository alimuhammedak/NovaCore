using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Api.Tests.IdentityServer;
using NovaCore.AspNetCore.Identity;
using NovaCore.Identity.OpenIddict;
using NovaCore.Modules.Catalog.Authorization;
using Xunit;

namespace NovaCore.Api.Tests.Databases;

/// <summary>
/// The identity provider add-on on a real database, the same on every provider: its store migrated by the host, a user
/// signs in at the host through Authorization Code + PKCE (the store writes the user's session, the authorization and the
/// tokens) and reaches the modules with the permissions of the store. A NUL in a request, which PostgreSQL refuses in a
/// parameter, is answered like any other address or request that can't be right. The derived classes run in the
/// <see cref="IdentityServerTestGroup"/> collection, apart from the parallel tests.
/// </summary>
public abstract class SignInScenarios<TFactory>(TFactory factory) : IClassFixture<TFactory>
    where TFactory : DatabaseApiFactory
{
    protected TFactory Factory { get; } = factory;

    [Fact]
    public async Task A_user_signed_in_at_the_host_reaches_the_modules_with_the_permissions_of_the_store()
    {
        Factory.Database.SkipIfUnavailable();
        await using (var scope = Factory.Services.CreateAsyncScope())
            await HostAccounts.AddClientAndUserAsync(scope.ServiceProvider, "reader@novacore.test", CatalogPermissions.ProductsRead);
        using var flow = new OidcFlow(Factory.Server);

        var tokens = await flow.SignInAsync("reader@novacore.test", HostAccounts.Password);

        Assert.Equal(HttpStatusCode.OK, (await flow.CallApiAsync("/api/v1/products", tokens.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await flow.CallApiAsync("/api/v1/payments", tokens.AccessToken)).StatusCode);
    }

    // The two removals wait for each other on a row lock, which each provider takes its own way (AdminTests plays the
    // overlap itself). Several rounds, since nothing here makes them overlap.
    [Fact]
    public async Task Two_administrators_removed_at_once_leave_one()
    {
        Factory.Database.SkipIfUnavailable();
        const string caller = "roles-manager@novacore.test";
        await using var scope = Factory.Services.CreateAsyncScope();
        await HostAccounts.AddClientAndUserAsync(scope.ServiceProvider, caller, "identity:users:manage");
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await users.AddClaimAsync((await users.FindByEmailAsync(caller))!, new Claim(NovaClaims.Permission, "identity:roles:manage"))).Succeeded);
        Assert.True((await scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>().CreateAsync(new ApplicationRole("Administrator"))).Succeeded);
        using var flow = new OidcFlow(Factory.Server);
        var accessToken = (await flow.SignInAsync(caller, HostAccounts.Password)).AccessToken;

        for (var round = 0; round < 5; round++)
        {
            var administrators = new[] { await AddAdministratorAsync(users, $"admin-{round}-a"), await AddAdministratorAsync(users, $"admin-{round}-b") };

            var answers = await Task.WhenAll(administrators.Select(id =>
                flow.CallApiAsync(HttpMethod.Delete, $"/api/v1/admin/users/{id}/roles/Administrator", accessToken, body: null)));

            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Select(answer => answer.StatusCode).Order());
            var left = Assert.Single(await users.GetUsersInRoleAsync("Administrator"));
            Assert.True((await users.DeleteAsync(left)).Succeeded);
        }
    }

    private static async Task<Guid> AddAdministratorAsync(UserManager<ApplicationUser> users, string name)
    {
        var email = $"{name}@novacore.test";
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, TwoFactorEnabled = true, CreatedAtUtc = TimeProvider.System.GetUtcNow() };
        Assert.True((await users.CreateAsync(user, HostAccounts.Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Administrator")).Succeeded);
        return user.Id;
    }

    // The answers an address without an account gets, and registration's for one Identity doesn't take.
    [Theory]
    [InlineData("/api/v1/auth/register", HttpStatusCode.BadRequest)]
    [InlineData("/api/v1/auth/resend-confirmation-email", HttpStatusCode.OK)]
    [InlineData("/api/v1/auth/password/forgot", HttpStatusCode.Accepted)]
    [InlineData("/api/v1/auth/password/reset", HttpStatusCode.BadRequest)]
    public async Task An_email_address_with_a_NUL_belongs_to_no_account(string path, HttpStatusCode expected)
    {
        Factory.Database.SkipIfUnavailable();
        using var client = Factory.CreateClient();

        using var response = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), new
        {
            email = "a\0b@novacore.test",
            password = HostAccounts.Password,
            code = "12345678",
            newPassword = HostAccounts.Password
        });

        Assert.Equal(expected, response.StatusCode);
    }

    // In a form the framework refuses it already.
    [Theory]
    [InlineData("client_id", "a\0b")]
    [InlineData("scope", "openid a\0b")]
    public async Task An_authorization_request_with_a_NUL_is_refused(string parameter, string value)
    {
        Factory.Database.SkipIfUnavailable();
        await using (var scope = Factory.Services.CreateAsyncScope())
            await HostAccounts.AddClientAndUserAsync(scope.ServiceProvider, $"nul-{parameter}@novacore.test", CatalogPermissions.ProductsRead);
        using var flow = new OidcFlow(Factory.Server);

        using var response = await flow.Browser.GetAsync(
            OidcFlow.AuthorizeUri("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", (parameter, value)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("client_id=a%00b")]
    [InlineData("post_logout_redirect_uri=https%3A%2F%2Fapp.test%2Fa%00b")]
    public async Task A_sign_out_request_with_a_NUL_is_refused(string query)
    {
        Factory.Database.SkipIfUnavailable();
        using var client = Factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"https://localhost/connect/endsession?{query}"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.AspNetCore.Identity;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// A client that goes away after its change of the account is saved doesn't stop what the change promises: the old
/// sessions end (<see cref="AbortAfterSave"/> aborts the request there, on every run). The request can't be repeated to
/// finish it: the old password, or the authenticator code, no longer works, and a role the account already has changes
/// nothing. A change the permissions depend on also drops the cached ones.
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed class AbortedRequestTests(AbortedRequestTests.Fixture fixture) : IClassFixture<AbortedRequestTests.Fixture>
{
    private const string Password = "a long passphrase for tests";

    private readonly IdentityServerTestHost _host = fixture.Host;

    /// <summary>The admin tests' host (an administrator who gives roles), whose client can go away after a save.</summary>
    public sealed class Fixture : AdminTests.Fixture
    {
        public AbortAfterSave Abort { get; } = new();

        protected override void Configure(WebApplicationBuilder builder)
        {
            base.Configure(builder);
            builder.Services.ConfigureDbContext<IdentityServerDbContext>(options => options.AddInterceptors(Abort));
        }
    }

    [Theory]
    [InlineData("change-password", nameof(ApplicationUser.PasswordHash))]
    [InlineData("logout-all", nameof(ApplicationUser.SecurityStamp))]
    public async Task The_sessions_end_although_the_client_left_after_the_save(string action, string savedProperty)
    {
        var user = await _host.CreateUserAsync($"left-{Guid.NewGuid():N}@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);
        var body = await BodyAsync(flow, user.Id, tokens.AccessToken, action);

        fixture.Abort.Arm(user.Id, savedProperty);
        await Assert.ThrowsAnyAsync<Exception>(() =>
            flow.CallApiAsync(HttpMethod.Post, $"/api/v1/auth/{action}", tokens.AccessToken, body));

        // The aborted request goes on without its client.
        await WaitUntilRevokedAsync(user.Email!);
        Assert.Equal("invalid_grant", await OidcFlow.ErrorFrom(await flow.RefreshAsync(tokens.RefreshToken)));
    }

    [Theory]
    [InlineData("2fa/enable", nameof(ApplicationUser.TwoFactorEnabled))]
    [InlineData("2fa/disable", nameof(ApplicationUser.TwoFactorEnabled))]
    [InlineData("role", nameof(ApplicationUser.ConcurrencyStamp))]
    public async Task The_sessions_and_the_cached_permissions_end_although_the_client_left_after_the_save(string action, string savedProperty)
    {
        var user = await _host.CreateUserAsync($"left-{Guid.NewGuid():N}@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);
        var (accessToken, path, body) = string.Equals(action, "role", StringComparison.Ordinal)
            ? (await fixture.AdminAccessTokenAsync(), $"/api/v1/admin/users/{user.Id}/roles", new { role = "User" })
            : (tokens.AccessToken, $"/api/v1/auth/{action}", await BodyAsync(flow, user.Id, tokens.AccessToken, action));

        // The cached permissions don't have the new one, so the answer turns only once they are dropped.
        Assert.Equal(HttpStatusCode.Forbidden, (await flow.CallApiAsync("/probe", tokens.AccessToken)).StatusCode);
        await ChangeAsync(user.Id, (users, account) =>
            users.AddClaimAsync(account, new Claim(NovaClaims.Permission, IdentityServerTestHost.ProbePermission)));
        Assert.Equal(HttpStatusCode.Forbidden, (await flow.CallApiAsync("/probe", tokens.AccessToken)).StatusCode);

        fixture.Abort.Arm(user.Id, savedProperty);
        await Assert.ThrowsAnyAsync<Exception>(() => flow.CallApiAsync(HttpMethod.Post, path, accessToken, body));

        await WaitUntilRevokedAsync(user.Email!);
        await WaitUntilAsync(
            async () => (await flow.CallApiAsync("/probe", tokens.AccessToken)).StatusCode == HttpStatusCode.OK,
            "The cached permissions weren't dropped.");
        Assert.Equal("invalid_grant", await OidcFlow.ErrorFrom(await flow.RefreshAsync(tokens.RefreshToken)));
    }

    private async Task<object?> BodyAsync(OidcFlow flow, Guid userId, string accessToken, string action)
    {
        switch (action)
        {
            case "change-password":
                return new { currentPassword = Password, newPassword = "another long passphrase" };
            case "2fa/enable":
                var setup = await flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/2fa/setup", accessToken, new { password = Password });
                Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
                var key = (await setup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sharedKey").GetString()!;
                return new { password = Password, code = AuthenticatorCode.For(key) };
            case "2fa/disable":
                // Turned on in the store: the API would end the session whose end the test waits for.
                await ChangeAsync(userId, (users, account) => users.ResetAuthenticatorKeyAsync(account));
                await ChangeAsync(userId, (users, account) => users.SetTwoFactorEnabledAsync(account, true));
                await using (var scope = _host.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                    var storedKey = (await users.GetAuthenticatorKeyAsync((await users.FindByIdAsync(userId.ToString()))!))!;
                    return new { password = Password, code = AuthenticatorCode.For(storedKey) };
                }

            default:
                return null;
        }
    }

    private async Task ChangeAsync(Guid userId, Func<UserManager<ApplicationUser>, ApplicationUser, Task<IdentityResult>> change)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await change(users, (await users.FindByIdAsync(userId.ToString()))!)).Succeeded);
    }

    private Task WaitUntilRevokedAsync(string email) => WaitUntilAsync(
        async () => (await _host.AuthorizationStatusesAsync(email)).All(status => string.Equals(status, "revoked", StringComparison.Ordinal)),
        "The sessions weren't revoked.");

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string otherwise)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            Assert.False(timeout.IsCancellationRequested, otherwise);
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        }
    }
}

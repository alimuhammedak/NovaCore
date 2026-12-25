using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Endpoints whose save of the account loses to a concurrent write of it (<see cref="ConcurrentUserWrite"/>, on every
/// run): the answer never reports a change the store doesn't have, and nothing that follows from the change (the audit
/// event, the revoked sessions) happens without it.
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed class LostUserSaveTests(LostUserSaveTests.Fixture fixture) : IClassFixture<LostUserSaveTests.Fixture>
{
    private const string Password = "a long passphrase for tests";

    private readonly IdentityServerTestHost _host = fixture.Host;

    /// <summary>The admin tests' host, with the concurrent writers on its store's contexts and its log kept.</summary>
    public sealed class Fixture : AdminTests.Fixture
    {
        public ConcurrentUserWrite Writes { get; } = new();

        public ConcurrentTokenWrite TokenWrites { get; } = new();

        public LogCapture Log { get; } = new();

        protected override void Configure(WebApplicationBuilder builder)
        {
            base.Configure(builder);
            builder.Logging.AddProvider(Log);
            builder.Services.ConfigureDbContext<IdentityServerDbContext>(options => options.AddInterceptors(Writes, TokenWrites));
        }
    }

    [Fact]
    public async Task A_lost_role_removal_is_a_conflict_and_changes_nothing()
    {
        var user = await _host.CreateUserAsync("lost-role@novacore.test", Password);
        await ChangeAsync(user.Id, (users, account) => users.AddToRoleAsync(account, "User"));
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);
        using var adminFlow = new OidcFlow(_host);
        var adminToken = await fixture.AdminAccessTokenAsync();
        var path = $"/api/v1/admin/users/{user.Id}/roles/User";

        fixture.Writes.Arm(user.Id);
        var lost = await adminFlow.CallApiAsync(HttpMethod.Delete, path, adminToken, body: null);

        Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
        Assert.True(await ReadAsync(user.Id, (users, account) => users.IsInRoleAsync(account, "User")));
        AssertNotAudited("role_removed", user);
        Assert.Equal(HttpStatusCode.OK, (await flow.RefreshAsync(tokens.RefreshToken)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await adminFlow.CallApiAsync(HttpMethod.Delete, path, adminToken, body: null)).StatusCode);
        Assert.False(await ReadAsync(user.Id, (users, account) => users.IsInRoleAsync(account, "User")));
    }

    // The refresh tokens are revoked apart from the account, so a lost security stamp left the provider's cookie signed in.
    [Fact]
    public async Task Signing_out_everywhere_ends_the_provider_session_although_its_save_was_lost()
    {
        var user = await _host.CreateUserAsync("lost-stamp@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);

        fixture.Writes.Arm(user.Id, nameof(ApplicationUser.SecurityStamp));
        var logoutAll = await flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/logout-all", tokens.AccessToken, body: null);

        Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);
        Assert.False(await HasProviderSessionAsync(flow));
        Assert.Equal("invalid_grant", await OidcFlow.ErrorFrom(await flow.RefreshAsync(tokens.RefreshToken)));
    }

    [Fact]
    public async Task Signing_out_everywhere_is_a_conflict_when_every_save_is_lost()
    {
        var user = await _host.CreateUserAsync("lost-stamps@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);

        fixture.Writes.Arm(user.Id, nameof(ApplicationUser.SecurityStamp), times: int.MaxValue);
        var logoutAll = await flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/logout-all", tokens.AccessToken, body: null);
        fixture.Writes.Disarm();

        Assert.Equal(HttpStatusCode.Conflict, logoutAll.StatusCode);
        AssertNotAudited("sessions_revoked", user);
        Assert.True(await HasProviderSessionAsync(flow));
        Assert.Equal(HttpStatusCode.OK, (await flow.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    // Enabling saves the recovery codes and the switch: whichever is lost, two-factor authentication stays off.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enabling_two_factor_whose_save_is_lost_is_a_conflict_and_leaves_it_off(bool loseTheRecoveryCodes)
    {
        var user = await _host.CreateUserAsync($"lost-enable-{Guid.NewGuid():N}@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);
        var key = await SetUpAsync(flow, tokens.AccessToken);

        if (loseTheRecoveryCodes)
            fixture.TokenWrites.Arm(user.Id, "RecoveryCodeHashes");
        else
            fixture.Writes.Arm(user.Id, nameof(ApplicationUser.TwoFactorEnabled));
        var lost = await TwoFactorAsync(flow, "enable", tokens.AccessToken, AuthenticatorCode.For(key));

        Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
        Assert.False(await ReadAsync(user.Id, (users, account) => users.GetTwoFactorEnabledAsync(account)));
        AssertNotAudited("two_factor_enabled", user);
        AssertNotAudited("sessions_revoked", user);
        Assert.Equal(HttpStatusCode.OK, (await flow.RefreshAsync(tokens.RefreshToken)).StatusCode);

        // The code is used up; the next one enables it.
        var enabled = await TwoFactorAsync(flow, "enable", tokens.AccessToken, AuthenticatorCode.For(key, stepsAhead: 1));
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Equal(10, (await enabled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes").GetArrayLength());
        Assert.True(await ReadAsync(user.Id, (users, account) => users.GetTwoFactorEnabledAsync(account)));
    }

    [Fact]
    public async Task New_recovery_codes_whose_save_is_lost_are_a_conflict_and_the_old_ones_stay()
    {
        var user = await _host.CreateUserAsync("lost-codes@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);
        var key = await SetUpAsync(flow, tokens.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await TwoFactorAsync(flow, "enable", tokens.AccessToken, AuthenticatorCode.For(key))).StatusCode);
        var stored = await RecoveryCodeHashesAsync(user.Id);

        fixture.TokenWrites.Arm(user.Id, "RecoveryCodeHashes");
        var lost = await TwoFactorAsync(flow, "enable", tokens.AccessToken, AuthenticatorCode.For(key, stepsAhead: 1));

        Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
        AssertNotAudited("recovery_codes_renewed", user);
        Assert.Equal(stored, await RecoveryCodeHashesAsync(user.Id));
    }

    [Fact]
    public async Task Disabling_two_factor_whose_save_is_lost_is_a_conflict_and_leaves_it_on()
    {
        var user = await _host.CreateUserAsync("lost-disable@novacore.test", Password);
        using var setupFlow = new OidcFlow(_host);
        var setupToken = (await setupFlow.SignInAsync(user.Email!, Password)).AccessToken;
        var key = await SetUpAsync(setupFlow, setupToken);
        Assert.Equal(HttpStatusCode.OK, (await TwoFactorAsync(setupFlow, "enable", setupToken, AuthenticatorCode.For(key))).StatusCode);
        using var flow = new OidcFlow(_host);
        var (verifier, afterPassword) = await flow.BeginSignInAsync(user.Email!, Password);
        var tokens = await flow.FinishSignInAsync(
            await flow.SubmitCodeAsync(await flow.Browser.GetAsync(afterPassword.Headers.Location), AuthenticatorCode.For(key, stepsAhead: 1)), verifier);

        fixture.Writes.Arm(user.Id, nameof(ApplicationUser.TwoFactorEnabled));
        var lost = await TwoFactorAsync(flow, "disable", tokens.AccessToken, AuthenticatorCode.For(key, stepsAhead: 2));

        Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
        Assert.True(await ReadAsync(user.Id, (users, account) => users.GetTwoFactorEnabledAsync(account)));
        Assert.Equal(key, await ReadAsync(user.Id, (users, account) => users.GetAuthenticatorKeyAsync(account)));
        AssertNotAudited("two_factor_disabled", user);
        Assert.Equal(HttpStatusCode.OK, (await flow.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    // A key the store doesn't have would be scanned into the authenticator app, and none of its codes would work.
    [Fact]
    public async Task A_new_authenticator_key_whose_save_is_lost_is_not_handed_out()
    {
        var user = await _host.CreateUserAsync("lost-key@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var accessToken = (await flow.SignInAsync(user.Email!, Password)).AccessToken;

        fixture.Writes.Arm(user.Id);
        var lost = await flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/2fa/setup", accessToken, new { password = Password });

        Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
        Assert.False((await lost.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("sharedKey", out _));
        Assert.Equal(await SetUpAsync(flow, accessToken), await ReadAsync(user.Id, (users, account) => users.GetAuthenticatorKeyAsync(account)));
    }

    private static Task<HttpResponseMessage> TwoFactorAsync(OidcFlow flow, string action, string accessToken, string code) =>
        flow.CallApiAsync(HttpMethod.Post, $"/api/v1/auth/2fa/{action}", accessToken, new { password = Password, code });

    private static async Task<string> SetUpAsync(OidcFlow flow, string accessToken)
    {
        var setup = await flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/2fa/setup", accessToken, new { password = Password });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        return (await setup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sharedKey").GetString()!;
    }

    // Signed in, the authorization endpoint answers with a code; signed out, it sends the browser to the sign-in page.
    private static async Task<bool> HasProviderSessionAsync(OidcFlow flow)
    {
        var authorize = await flow.Browser.GetAsync(OidcFlow.AuthorizeUri(OidcFlow.NewPkce().Challenge));
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        return authorize.Headers.Location!.ToString().StartsWith(IdentityServerTestHost.RedirectUri, StringComparison.Ordinal);
    }

    private void AssertNotAudited(string securityEvent, ApplicationUser user) =>
        Assert.DoesNotContain(fixture.Log.Messages, message =>
            message.StartsWith($"SECURITY {securityEvent} User={user.Id}", StringComparison.Ordinal));

    private async Task ChangeAsync(Guid userId, Func<UserManager<ApplicationUser>, ApplicationUser, Task<IdentityResult>> change) =>
        Assert.True((await ReadAsync(userId, change)).Succeeded);

    private async Task<T> ReadAsync<T>(Guid userId, Func<UserManager<ApplicationUser>, ApplicationUser, Task<T>> read)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await read(users, (await users.FindByIdAsync(userId.ToString()))!);
    }

    private async Task<string?> RecoveryCodeHashesAsync(Guid userId)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>().UserTokens
            .Where(token => token.UserId == userId && token.Name == "RecoveryCodeHashes")
            .Select(token => token.Value)
            .SingleAsync();
    }
}

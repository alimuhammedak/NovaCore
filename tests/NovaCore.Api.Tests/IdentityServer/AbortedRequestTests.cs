using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// A client that goes away after its change of the account is saved doesn't stop what the change promises: the old
/// sessions end (<see cref="AbortAfterSave"/> aborts the request there, on every run). The request can't be repeated to
/// finish it: the old password, or the authenticator code, no longer works.
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed class AbortedRequestTests(AbortedRequestTests.Fixture fixture) : IClassFixture<AbortedRequestTests.Fixture>
{
    private const string Password = "a long passphrase for tests";

    private readonly IdentityServerTestHost _host = fixture.Host;

    public sealed class Fixture : IdentityServerFixture
    {
        public AbortAfterSave Abort { get; } = new();

        protected override void Configure(WebApplicationBuilder builder) =>
            builder.Services.ConfigureDbContext<IdentityServerDbContext>(options => options.AddInterceptors(Abort));
    }

    [Theory]
    [InlineData("change-password", nameof(ApplicationUser.PasswordHash))]
    [InlineData("logout-all", nameof(ApplicationUser.SecurityStamp))]
    [InlineData("2fa/enable", nameof(ApplicationUser.TwoFactorEnabled))]
    public async Task The_sessions_end_although_the_client_left_after_the_save(string action, string savedProperty)
    {
        var user = await _host.CreateUserAsync($"left-{Guid.NewGuid():N}@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);
        var body = await BodyAsync(flow, tokens.AccessToken, action);

        fixture.Abort.Arm(user.Id, savedProperty);
        await Assert.ThrowsAnyAsync<Exception>(() =>
            flow.CallApiAsync(HttpMethod.Post, $"/api/v1/auth/{action}", tokens.AccessToken, body));

        // The aborted request goes on without its client.
        await WaitUntilRevokedAsync(user.Email!);
        Assert.Equal("invalid_grant", await OidcFlow.ErrorFrom(await flow.RefreshAsync(tokens.RefreshToken)));
    }

    private static async Task<object?> BodyAsync(OidcFlow flow, string accessToken, string action)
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
            default:
                return null;
        }
    }

    private async Task WaitUntilRevokedAsync(string email)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while ((await _host.AuthorizationStatusesAsync(email)).Any(status => !string.Equals(status, "revoked", StringComparison.Ordinal)))
        {
            Assert.False(timeout.IsCancellationRequested, "The sessions weren't revoked.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        }
    }
}

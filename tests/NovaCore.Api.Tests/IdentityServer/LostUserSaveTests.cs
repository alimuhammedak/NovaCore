using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Endpoints whose save of the account loses to a concurrent write of it (<see cref="ConcurrentUserWrite"/>, on every
/// run): the answer never reports a change the store doesn't have, and nothing that follows from the change (the audit
/// event, the revoked sessions) happens without it. A wrong guess whose count is lost is counted again, so guesses that
/// overlap lock the account after as many as guesses in turn.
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

        public RoleGrantRace RoleGrants { get; } = new();

        public BeforeSaveRace PasswordSaves { get; } = new(entry =>
            entry is { State: EntityState.Modified, Entity: ApplicationUser }
            && !Equals(entry.Property(nameof(ApplicationUser.PasswordHash)).OriginalValue, entry.Property(nameof(ApplicationUser.PasswordHash)).CurrentValue));

        public RefusingUserValidator Validator { get; } = new();

        public LogCapture Log { get; } = new();

        protected override void Configure(WebApplicationBuilder builder)
        {
            base.Configure(builder);
            builder.Logging.AddProvider(Log);
            builder.Services.AddSingleton<IUserValidator<ApplicationUser>>(Validator);
            builder.Services.ConfigureDbContext<IdentityServerDbContext>(options => options.AddInterceptors(Writes, TokenWrites, RoleGrants, PasswordSaves));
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

    // Nobody gives the account the role later, so an account stored before its role (a process that stops in between, a lost
    // save) would stay without the User role's permissions for good.
    [Theory]
    [InlineData("register")]
    [InlineData("invite")]
    public async Task A_new_account_is_not_stored_before_its_User_role(string how)
    {
        var email = $"with-role-{Guid.NewGuid():N}@novacore.test";
        var storedBeforeTheRole = new List<bool>();

        fixture.RoleGrants.Arm(async id =>
        {
            await using var scope = _host.Services.CreateAsyncScope();
            storedBeforeTheRole.Add(await scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>().Users
                .AnyAsync(account => account.Id == id, TestContext.Current.CancellationToken));
        });
        await OpenAccountAsync(how, email);

        Assert.Equal([false], storedBeforeTheRole);
        Assert.Equal(["User"], await RolesAsync(email));
    }

    // The context of the lost save goes on (an invitation of the account, say) and must not try to save the role again.
    [Fact]
    public async Task The_context_can_save_something_else_although_every_save_of_a_role_was_lost()
    {
        var user = await _host.CreateUserAsync("lost-grants@novacore.test", Password);
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = (await users.FindByIdAsync(user.Id.ToString()))!;

        fixture.RoleGrants.Arm(id => ChangeAsync(id, (others, stored) => others.UpdateAsync(stored)), times: 6);
        Assert.False((await users.AddToRoleAsync(account, "User")).Succeeded);
        var invited = await scope.ServiceProvider.GetRequiredService<AccountInvitations>().InviteAsync(user.Email!, TestContext.Current.CancellationToken);

        Assert.True(invited.IsSuccess);
        Assert.Empty(await RolesAsync(user.Email!));
    }

    // S-1: a removal lost to another write (a wrong guess that counts, say) would leave the first password behind the
    // confirmation link already sent.
    [Fact]
    public async Task A_second_registration_removes_the_first_password_although_its_save_was_lost()
    {
        var email = $"lost-removal-{Guid.NewGuid():N}@novacore.test";
        await OpenAccountAsync("register", email);
        var id = await IdOfAsync(email);

        fixture.Writes.Arm(id, nameof(ApplicationUser.PasswordHash));
        var again = await _host.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email, password = "another long passphrase" });

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.False(await ReadAsync(id, (users, account) => users.HasPasswordAsync(account)));
        Assert.Contains(fixture.Log.Messages, message => message.StartsWith($"SECURITY registration_repeated User={id}", StringComparison.Ordinal));
    }

    // The mailbox confirmed the account in the meantime: its password is the owner's now and stays.
    [Fact]
    public async Task A_second_registration_whose_removal_lost_to_the_confirmation_keeps_the_password()
    {
        var email = $"lost-to-confirmation-{Guid.NewGuid():N}@novacore.test";
        await OpenAccountAsync("register", email);
        var id = await IdOfAsync(email);

        fixture.PasswordSaves.Arm(() => ChangeAsync(id, async (users, account) =>
            await users.ConfirmEmailAsync(account, await users.GenerateEmailConfirmationTokenAsync(account))));
        var again = await _host.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email, password = "another long passphrase" });

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(await ReadAsync(id, (users, account) => users.CheckPasswordAsync(account, Password)));
        Assert.DoesNotContain(fixture.Log.Messages, message => message.StartsWith($"SECURITY registration_repeated User={id}", StringComparison.Ordinal));
    }

    // The page that sets an unconfirmed account's first password confirms the address too: both or neither. A password
    // without the confirmation is refused by every later use of the link.
    [Fact]
    public async Task A_password_set_from_the_link_is_not_saved_without_the_confirmation()
    {
        var email = $"lost-confirmation-{Guid.NewGuid():N}@novacore.test";
        await using (var scope = _host.Services.CreateAsyncScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<AccountInvitations>()
                .CreateAccountAsync(email, null, TestContext.Current.CancellationToken)).IsSuccess);
        var id = await IdOfAsync(email);
        var token = await ReadAsync(id, (users, account) => users.GeneratePasswordResetTokenAsync(account));
        var link = new Uri(QueryHelpers.AddQueryString("/account/reset-password", new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["userId"] = id.ToString(),
            ["token"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token))
        }), UriKind.Relative);
        using var flow = new OidcFlow(_host);

        fixture.Writes.Arm(id, nameof(ApplicationUser.EmailConfirmed));
        using var lost = await SetPasswordAsync(flow, link);

        Assert.Equal(HttpStatusCode.OK, lost.StatusCode);
        Assert.False(await ReadAsync(id, (users, account) => users.HasPasswordAsync(account)));
        AssertNotAudited("email_confirmed", id);

        using var set = await SetPasswordAsync(flow, link);
        Assert.Contains("Password set", await set.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(await ReadAsync(id, (_, account) => Task.FromResult(account is { EmailConfirmed: true, PasswordHash: not null })));
    }

    private static async Task<HttpResponseMessage> SetPasswordAsync(OidcFlow flow, Uri link) =>
        await flow.SubmitFormAsync(await flow.Browser.GetAsync(link), "/account/reset-password", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Password"] = Password,
            ["ConfirmPassword"] = Password
        });

    [Fact]
    public async Task A_role_an_administrator_gives_is_saved_although_its_first_save_was_lost()
    {
        var user = await _host.CreateUserAsync("lost-assignment@novacore.test", Password);
        using var adminFlow = new OidcFlow(_host);
        var adminToken = await fixture.AdminAccessTokenAsync();

        fixture.RoleGrants.Arm(id => ChangeAsync(id, (users, account) => users.UpdateAsync(account)));
        var assigned = await adminFlow.CallApiAsync(HttpMethod.Post, $"/api/v1/admin/users/{user.Id}/roles", adminToken, new { role = "User" });

        Assert.Equal(HttpStatusCode.NoContent, assigned.StatusCode);
        Assert.Equal(["User"], await RolesAsync(user.Email!));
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

    // Without a new stamp the provider's cookie stays signed in, so the answer isn't a success. The refresh tokens end
    // whatever kept the stamp from being saved: an account that a validator refuses would never get rid of them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signing_out_everywhere_without_a_new_stamp_ends_the_refresh_tokens_and_is_a_conflict(bool refusedByAValidator)
    {
        var user = await _host.CreateUserAsync($"lost-stamps-{Guid.NewGuid():N}@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var tokens = await flow.SignInAsync(user.Email!, Password);

        if (refusedByAValidator)
            fixture.Validator.Refuse(user.Id);
        else
            fixture.Writes.Arm(user.Id, nameof(ApplicationUser.SecurityStamp), times: int.MaxValue);
        var logoutAll = await flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/logout-all", tokens.AccessToken, body: null);
        fixture.Writes.Disarm();

        Assert.Equal(HttpStatusCode.Conflict, logoutAll.StatusCode);
        Assert.Contains(fixture.Log.Messages, message => message.StartsWith($"SECURITY sessions_revoked User={user.Id}", StringComparison.Ordinal));
        Assert.Equal("invalid_grant", await OidcFlow.ErrorFrom(await flow.RefreshAsync(tokens.RefreshToken)));
        Assert.True(await HasProviderSessionAsync(flow));
    }

    // The repeat works on a copy of the account in a scope of its own. A product goes on with the one it passed in: it mails
    // a link whose token holds the security stamp, or saves another change.
    [Theory]
    [InlineData("stamp")]
    [InlineData("count")]
    [InlineData("role")]
    public async Task The_callers_account_is_up_to_date_after_a_repeated_write(string write)
    {
        const string newPassword = "another long passphrase";
        var user = await _host.CreateUserAsync($"lost-copy-{write}@novacore.test", Password);
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = (await users.FindByIdAsync(user.Id.ToString()))!;

        fixture.Writes.Arm(user.Id);
        var written = write switch
        {
            "stamp" => await users.UpdateSecurityStampAsync(account),
            "count" => await users.AccessFailedAsync(account),
            _ => await users.AddToRoleAsync(account, "User")
        };
        Assert.True(written.Succeeded);
        var token = await users.GeneratePasswordResetTokenAsync(account);
        account.DisplayName = "Saved afterwards";
        var saved = await users.UpdateAsync(account);

        Assert.True((await ReadAsync(user.Id, (others, stored) => others.ResetPasswordAsync(stored, token, newPassword))).Succeeded);
        Assert.True(saved.Succeeded);
        Assert.Equal("Saved afterwards", await ReadAsync(user.Id, (_, stored) => Task.FromResult(stored.DisplayName)));
        Assert.Equal(string.Equals(write, "count", StringComparison.Ordinal) ? 1 : 0,
            await ReadAsync(user.Id, (others, stored) => others.GetAccessFailedCountAsync(stored)));
        Assert.Equal(string.Equals(write, "role", StringComparison.Ordinal), await ReadAsync(user.Id, (others, stored) => others.IsInRoleAsync(stored, "User")));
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

    // Every place that counts a wrong password or code, SignInManager's own counting (a confirmed account's password, an
    // authenticator code) among them: a count lost to a concurrent write would leave room for one more guess.
    [Theory]
    [InlineData("sign-in")]
    [InlineData("sign-in-unconfirmed")]
    [InlineData("authenticator-code")]
    [InlineData("recovery-code")]
    [InlineData("change-password")]
    [InlineData("two-factor-password")]
    [InlineData("two-factor-code")]
    public async Task A_wrong_guess_whose_count_was_lost_is_counted_again(string guess)
    {
        var user = await _host.CreateUserAsync($"lost-count-{guess}@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var guessAsync = await WrongGuessAsync(flow, user, guess);

        fixture.Writes.Arm(user.Id, nameof(ApplicationUser.AccessFailedCount));
        await guessAsync();
        fixture.Writes.Disarm();

        Assert.Equal(1, await ReadAsync(user.Id, (users, account) => users.GetAccessFailedCountAsync(account)));
    }

    [Fact]
    public async Task The_fifth_wrong_password_locks_the_account_although_its_count_was_lost()
    {
        var user = await _host.CreateUserAsync("lost-fifth@novacore.test", Password);
        using var flow = new OidcFlow(_host);
        var guessAsync = await WrongGuessAsync(flow, user, "sign-in");
        for (var attempt = 1; attempt < 5; attempt++)
            await guessAsync();

        fixture.Writes.Arm(user.Id, nameof(ApplicationUser.AccessFailedCount));
        await guessAsync();

        Assert.True(await ReadAsync(user.Id, (users, account) => users.IsLockedOutAsync(account)));
        Assert.Contains(fixture.Log.Messages, message => message.StartsWith($"SECURITY account_locked_out User={user.Id}", StringComparison.Ordinal));
    }

    // The overlap itself, without the interceptor: every request has read the account before any of them counts. The sixth
    // finds it locked, so its guess starts no new count.
    [Fact]
    public async Task Wrong_guesses_that_read_the_account_together_lock_it_at_the_fifth()
    {
        var user = await _host.CreateUserAsync("lost-overlap@novacore.test", Password);
        var requests = new List<(AsyncServiceScope Scope, UserManager<ApplicationUser> Users, ApplicationUser Account)>();
        for (var request = 0; request < 6; request++)
        {
            var scope = _host.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            requests.Add((scope, users, (await users.FindByIdAsync(user.Id.ToString()))!));
        }

        var locked = new List<bool>();
        foreach (var (scope, users, account) in requests)
        {
            await users.AccessFailedAsync(account);
            locked.Add(await users.IsLockedOutAsync(account));
            await scope.DisposeAsync();
        }

        Assert.Equal([false, false, false, false, true, true], locked);
        Assert.True(await ReadAsync(user.Id, (users, account) => users.IsLockedOutAsync(account)));
        Assert.Equal(0, await ReadAsync(user.Id, (users, account) => users.GetAccessFailedCountAsync(account)));
    }

    private async Task OpenAccountAsync(string how, string email)
    {
        if (string.Equals(how, "register", StringComparison.Ordinal))
        {
            var registered = await _host.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
            return;
        }

        await using var scope = _host.Services.CreateAsyncScope();
        var invited = await scope.ServiceProvider.GetRequiredService<AccountInvitations>().InviteAsync(email, TestContext.Current.CancellationToken);
        Assert.True(invited.IsSuccess);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>().Invitations
            .CountAsync(invitation => invitation.UserId == invited.Value, TestContext.Current.CancellationToken));
    }

    private async Task<IList<string>> RolesAsync(string email)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetRolesAsync((await users.FindByEmailAsync(email))!);
    }

    // Brings the account to where the guess is made; the returned call makes it.
    private async Task<Func<Task>> WrongGuessAsync(OidcFlow flow, ApplicationUser user, string guess)
    {
        const string wrongPassword = "not the right passphrase";
        switch (guess)
        {
            case "sign-in":
            case "sign-in-unconfirmed":
                if (string.Equals(guess, "sign-in-unconfirmed", StringComparison.Ordinal))
                    await ChangeAsync(user.Id, (users, account) =>
                    {
                        account.EmailConfirmed = false;
                        return users.UpdateAsync(account);
                    });
                return () => flow.BeginSignInAsync(user.Email!, wrongPassword);

            case "authenticator-code":
            case "recovery-code":
                await ChangeAsync(user.Id, (users, account) => users.ResetAuthenticatorKeyAsync(account));
                await ChangeAsync(user.Id, (users, account) => users.SetTwoFactorEnabledAsync(account, true));
                var key = (await ReadAsync(user.Id, (users, account) => users.GetAuthenticatorKeyAsync(account)))!;
                var (_, afterPassword) = await flow.BeginSignInAsync(user.Email!, Password);
                var codePage = await flow.Browser.GetAsync(afterPassword.Headers.Location);
                var code = string.Equals(guess, "recovery-code", StringComparison.Ordinal) ? "BCDFG-HJKMN" : AuthenticatorCode.WrongFor(key);
                return () => flow.SubmitCodeAsync(codePage, code);

            default:
                var accessToken = (await flow.SignInAsync(user.Email!, Password)).AccessToken;
                var sharedKey = await SetUpAsync(flow, accessToken);
                return guess switch
                {
                    "change-password" => () => flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/change-password", accessToken,
                        new { currentPassword = wrongPassword, newPassword = "another long passphrase" }),
                    "two-factor-password" => () => flow.CallApiAsync(HttpMethod.Post, "/api/v1/auth/2fa/setup", accessToken,
                        new { password = wrongPassword }),
                    _ => () => TwoFactorAsync(flow, "enable", accessToken, AuthenticatorCode.WrongFor(sharedKey))
                };
        }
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

    private void AssertNotAudited(string securityEvent, ApplicationUser user) => AssertNotAudited(securityEvent, user.Id);

    private void AssertNotAudited(string securityEvent, Guid userId) =>
        Assert.DoesNotContain(fixture.Log.Messages, message =>
            message.StartsWith($"SECURITY {securityEvent} User={userId}", StringComparison.Ordinal));

    private async Task<Guid> IdOfAsync(string email)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!.Id;
    }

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

    /// <summary>A product's own rule, which an account saved before the rule came no longer passes.</summary>
    public sealed class RefusingUserValidator : IUserValidator<ApplicationUser>
    {
        private readonly ConcurrentDictionary<Guid, bool> _refused = new();

        public void Refuse(Guid userId) => _refused[userId] = true;

        public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(_refused.ContainsKey(user.Id)
                ? IdentityResult.Failed(new IdentityError { Code = "Refused", Description = "Refused by the test." })
                : IdentityResult.Success);
    }
}

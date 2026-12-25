using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Abstractions.Results;
using NovaCore.AspNetCore.Identity;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// Opening an account without inviting anyone (PLAN F11.2, D-111 (2)): no invitation, no email, an existing account stays
/// as it is, and two calls at once open one. Until it is invited the account is an invited one's equal: nobody signs in,
/// the anonymous endpoints answer as for any address, and only the mailbox sets its password (S-1, S-2).
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed partial class AccountCreationTests(InvitationTests.Fixture fixture) : IClassFixture<InvitationTests.Fixture>
{
    private const string Password = "a long passphrase for tests";
    private const string NewPassword = "an invited passphrase";

    private readonly IdentityServerTestHost _host = fixture.Host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_created_account_has_no_password_no_confirmation_no_invitation_and_no_email()
    {
        const string email = "opened@novacore.test";

        var id = await CreatedAsync(email, "Opened Person");

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByEmailAsync(email))!;
            Assert.Equal(id, account.Id);
            Assert.Equal(email, account.UserName);
            Assert.Equal("Opened Person", account.DisplayName);
            Assert.False(account.EmailConfirmed);
            Assert.False(await users.HasPasswordAsync(account));
            Assert.Equal(["User"], await users.GetRolesAsync(account), StringComparer.Ordinal);
            Assert.False(await scope.ServiceProvider.GetRequiredService<IdentityServerDbContext>().Invitations
                .AnyAsync(invitation => invitation.UserId == id, Cancellation));
        }

        Assert.Empty(await EmailsToAsync(email, "after-opened@novacore.test"));
    }

    // By the account's id, never its address (Y-35), and only when an account was opened.
    [Fact]
    public async Task The_audit_log_names_a_created_account_and_who_created_it_once()
    {
        const string email = "opened-audit@novacore.test";
        var creator = Guid.NewGuid().ToString();
        Guid id;
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(NovaClaims.Subject, creator)], "test"))
            };
            var invitations = scope.ServiceProvider.GetRequiredService<AccountInvitations>();
            id = (await invitations.CreateAccountAsync(email, null, Cancellation)).Value;
            Assert.Equal(id, (await invitations.CreateAccountAsync(email, null, Cancellation)).Value);
        }

        Assert.Equal([$"SECURITY account_created User={id} By={creator}"], AuditOf("account_created", id), StringComparer.Ordinal);
        Assert.DoesNotContain(fixture.Log.Messages, message =>
            message.StartsWith("SECURITY", StringComparison.Ordinal) && message.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_invitation_still_records_only_itself()
    {
        var id = await InviteAsync("invited-only@novacore.test");

        Assert.Single(AuditOf("invitation_created", id));
        Assert.Empty(AuditOf("account_created", id));
    }

    [Fact]
    public async Task An_existing_account_keeps_everything_and_gives_its_id()
    {
        var existing = await _host.CreateUserAsync("opened-before@novacore.test", Password);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var named = (await users.FindByIdAsync(existing.Id.ToString()))!;
            named.DisplayName = "Their own name";
            Assert.True((await users.UpdateAsync(named)).Succeeded);
        }

        var before = await SnapshotAsync(existing.Email!);
        // The address in another case is the same account.
        Assert.Equal(existing.Id, await CreatedAsync("Opened-Before@novacore.test", "Another name"));

        Assert.Equal(before, await SnapshotAsync(existing.Email!));
        Assert.Empty(AuditOf("account_created", existing.Id));
        using var browser = new OidcFlow(_host);
        Assert.False(string.IsNullOrEmpty((await browser.SignInAsync(existing.Email!, Password)).AccessToken));
    }

    [Theory]
    [InlineData("open#ed@novacore.test")]
    [InlineData("not an address")]
    public async Task An_address_the_account_rules_refuse_gets_the_invitations_error(string email)
    {
        var refused = await CreateAsync(email);

        Assert.Equal(("invitation.invalid_email", ErrorType.Validation), (refused.Error.Code, refused.Error.Type));
    }

    // The user name's column holds 256: SQLite doesn't enforce it, SQL Server and PostgreSQL fail the insert.
    [Fact]
    public async Task An_address_longer_than_a_user_name_may_be_is_refused()
    {
        const string domain = "@novacore.test";
        var longest = new string('a', 256 - domain.Length) + domain;

        Assert.Equal("invitation.invalid_email", (await CreateAsync("a" + longest)).Error.Code);
        Assert.True((await CreateAsync(longest)).IsSuccess);
    }

    [Fact]
    public async Task An_address_another_account_holds_as_its_user_name_is_a_conflict()
    {
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.CreateAsync(new ApplicationUser
            {
                UserName = "opened-held@novacore.test",
                Email = "opened-held-elsewhere@novacore.test",
                CreatedAtUtc = TimeProvider.System.GetUtcNow()
            })).Succeeded);
        }

        var refused = await CreateAsync("opened-held@novacore.test");

        Assert.Equal(("invitation.address_taken", ErrorType.Conflict), (refused.Error.Code, refused.Error.Type));
    }

    [Fact]
    public async Task A_display_name_over_registrations_limit_is_a_validation_error_and_opens_no_account()
    {
        const string email = "opened-long-name@novacore.test";

        var refused = await CreateAsync(email, new string('n', 129));

        Assert.Equal(("invitation.invalid_display_name", ErrorType.Validation), (refused.Error.Code, refused.Error.Type));
        await using (var scope = _host.Services.CreateAsyncScope())
            Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
        Assert.True((await CreateAsync(email, new string('n', 128))).IsSuccess);
    }

    // Identity's managers take no token, so a call that didn't check it would open the account all the same.
    [Fact]
    public async Task A_cancelled_call_throws_and_opens_no_account()
    {
        const string email = "opened-cancelled@novacore.test";
        await using var scope = _host.Services.CreateAsyncScope();
        var invitations = scope.ServiceProvider.GetRequiredService<AccountInvitations>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            invitations.CreateAccountAsync(email, null, new CancellationToken(canceled: true)));

        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
    }

    // PostgreSQL can't store it, and refuses an address with one already in the lookup (SignInScenarios).
    [Fact]
    public async Task A_NUL_in_the_name_or_the_address_is_a_validation_error()
    {
        Assert.Equal("invitation.invalid_display_name", (await CreateAsync("opened-nul@novacore.test", "a\0b")).Error.Code);
        Assert.Equal("invitation.invalid_email", (await CreateAsync("opened\0nul@novacore.test")).Error.Code);
    }

    // Both calls pass Identity's user validation before either inserts (AccountCreationRace).
    [Fact]
    public async Task Concurrent_calls_for_one_new_address_open_one_account()
    {
        fixture.Creations.Arm(2);
        var ids = await Task.WhenAll(
            CreatedAsync("opened-race@novacore.test", "One"),
            CreatedAsync("opened-race@novacore.test", "Two"));

        var id = Assert.Single(ids.Distinct());
        Assert.Single(AuditOf("account_created", id));
    }

    // Pre-account hijacking (S-1, R-155) in the same instant: whichever registration inserts the account, nobody has proven
    // the address, so neither password may end up behind the winner's confirmation link.
    [Fact]
    public async Task Two_registrations_of_one_new_address_at_once_leave_neither_password()
    {
        const string email = "registered-race@novacore.test";
        using var client = _host.CreateClient();

        fixture.Creations.Arm(2);
        var answers = await Task.WhenAll(new[] { Password, NewPassword }.Select(password =>
            client.PostAsJsonAsync(new Uri("/api/v1/auth/register", UriKind.Relative), new { email, password }, Cancellation)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        Assert.Equal(await answers[0].Content.ReadAsStringAsync(Cancellation), await answers[1].Content.ReadAsStringAsync(Cancellation));
        Assert.Null((await SnapshotAsync(email)).PasswordHash);
        Assert.Single(await EmailsToAsync(email, "after-registered-race@novacore.test"),
            message => string.Equals(message.Subject, "Set your password", StringComparison.Ordinal));
    }

    // S-1, S-2: what anyone can ask for the address before the invitation. The answers are a new address's, the account
    // stays without a password and unconfirmed, and the only email is the link that lets the mailbox set the password.
    [Fact]
    public async Task Before_its_invitation_an_account_gives_nothing_away_and_only_the_mailbox_can_claim_it()
    {
        const string email = "opened-claimed@novacore.test";
        const string unknown = "opened-unknown@novacore.test";
        var id = await CreatedAsync(email, "Prepared");
        var before = await SnapshotAsync(email);
        using var client = _host.CreateClient();

        foreach (var (path, body) in new (string, Func<string, object>)[]
                 {
                     ("/api/v1/auth/resend-confirmation-email", address => new { email = address }),
                     ("/api/v1/auth/password/forgot", address => new { email = address }),
                     ("/api/v1/auth/register", address => new { email = address, password = Password, displayName = "Someone" })
                 })
        {
            using var known = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body(email), Cancellation);
            using var other = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body(unknown), Cancellation);
            Assert.True(known.IsSuccessStatusCode);
            Assert.Equal(other.StatusCode, known.StatusCode);
            Assert.Equal(await other.Content.ReadAsStringAsync(Cancellation), await known.Content.ReadAsStringAsync(Cancellation));
        }

        // Even a genuine confirmation token doesn't confirm an account without a password.
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByEmailAsync(email))!;
            var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GenerateEmailConfirmationTokenAsync(account)));
            using var confirmed = await client.GetAsync(new Uri($"/api/v1/auth/confirm-email?userId={id}&token={token}", UriKind.Relative), Cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, confirmed.StatusCode);
        }

        Assert.Equal(before, await SnapshotAsync(email));
        using (var stranger = new OidcFlow(_host))
            Assert.NotEqual(HttpStatusCode.Redirect, (await stranger.BeginSignInAsync(email, Password)).AfterPassword.StatusCode);
        var sent = Assert.Single(await EmailsToAsync(email, "after-opened-claimed@novacore.test"));
        Assert.Equal("Set your password", sent.Subject);
    }

    [Fact]
    public async Task An_account_opened_first_is_invited_later_with_the_same_id_and_name()
    {
        const string email = "opened-then-invited@novacore.test";
        var id = await CreatedAsync(email, "Prepared");

        Assert.Equal(id, await InviteAsync(email));

        var invitation = Assert.Single(await fixture.Emails.WaitForAsync(message => string.Equals(message.To, email, StringComparison.Ordinal)));
        var link = new Uri(WebUtility.HtmlDecode(Link().Match(invitation.HtmlBody).Groups["link"].Value));
        using var client = _host.CreateClient();
        using var accepted = await client.PostAsJsonAsync(new Uri("/api/v1/auth/invitations/accept", UriKind.Relative),
            new { token = QueryHelpers.ParseQuery(link.Query)["token"].ToString(), password = NewPassword }, Cancellation);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("Prepared", (await SnapshotAsync(email)).DisplayName);
        using var browser = new OidcFlow(_host);
        Assert.False(string.IsNullOrEmpty((await browser.SignInAsync(email, NewPassword)).AccessToken));
    }

    private async Task<Result<Guid>> CreateAsync(string email, string? displayName = null)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AccountInvitations>().CreateAccountAsync(email, displayName, Cancellation);
    }

    private async Task<Guid> CreatedAsync(string email, string? displayName) => (await CreateAsync(email, displayName)).Value;

    private async Task<Guid> InviteAsync(string email)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AccountInvitations>().InviteAsync(email, Cancellation)).Value;
    }

    // What a call that changes nothing leaves alone: the concurrency stamp moves with every save of the account.
    private async Task<(string? DisplayName, bool Confirmed, string? PasswordHash, string? SecurityStamp, string? ConcurrencyStamp)> SnapshotAsync(string email)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var account = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
        return (account.DisplayName, account.EmailConfirmed, account.PasswordHash, account.SecurityStamp, account.ConcurrencyStamp);
    }

    private IReadOnlyList<string> AuditOf(string securityEvent, Guid id) =>
        [.. fixture.Log.Messages.Where(message => message.StartsWith($"SECURITY {securityEvent} User={id}", StringComparison.Ordinal))];

    // The emails go out in the order queued: once a later one has gone, an earlier one would have too.
    private async Task<IReadOnlyList<SentEmail>> EmailsToAsync(string email, string later)
    {
        await InviteAsync(later);
        await fixture.Emails.WaitForAsync(message => string.Equals(message.To, later, StringComparison.Ordinal));
        return [.. fixture.Emails.Sent.Where(message => string.Equals(message.To, email, StringComparison.Ordinal))];
    }

    [GeneratedRegex("href=\"(?<link>[^\"]+)\"", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Link();
}

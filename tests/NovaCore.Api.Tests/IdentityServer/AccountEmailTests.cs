using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// D-111 (3): the provider hands a sender its emails with their kind and the link or code apart, so a consumer brands
/// them without comparing subjects or parsing the HTML. The subjects and bodies are pinned too: a sender written before
/// the typed member still gets exactly them.
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed class AccountEmailTests(AccountEmailTests.Fixture fixture) : IClassFixture<AccountEmailTests.Fixture>
{
    private const string Password = "a long passphrase for tests";
    private const string OtherPassword = "a brand new passphrase";
    private const string Register = "/api/v1/auth/register";

    private readonly IdentityServerTestHost _host = fixture.Host;

    public sealed class Fixture : IdentityServerFixture
    {
        public TypedEmailSender Emails { get; } = new();

        protected override void Configure(WebApplicationBuilder builder) =>
            builder.Services.AddSingleton<IEmailSender>(Emails);
    }

    [Fact]
    public async Task A_registration_sends_an_email_confirmation_with_its_link()
    {
        const string address = "typed-register@novacore.test";
        using var client = _host.CreateClient();

        await PostAsync(client, Register, new { email = address, password = Password });

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.EmailConfirmation);
        var link = AssertLink(email, "/api/v1/auth/confirm-email?userId=");
        Assert.Equal("Confirm your account", email.Subject);
        Assert.Equal($"Welcome! Confirm your email address: <a href=\"{link}\">Confirm</a>", email.HtmlBody);
        // The plain URL, not the HTML-encoded one: it works as it is.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri(link), TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task A_repeated_registration_sends_a_password_setup_with_its_link()
    {
        const string address = "typed-setup@novacore.test";
        using var client = _host.CreateClient();
        await PostAsync(client, Register, new { email = address, password = Password });

        await PostAsync(client, Register, new { email = address, password = OtherPassword });

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.PasswordSetup);
        var link = AssertLink(email, "/account/reset-password?userId=");
        Assert.Equal("Set your password", email.Subject);
        Assert.Equal(
            "This address was registered again before anyone confirmed it, so no password chosen at registration works. "
            + $"If you are registering, set your password here; it also confirms the address: <a href=\"{HtmlEncoder.Default.Encode(link)}\">Set your password</a>. "
            + "If you didn't register, ignore this email.",
            email.HtmlBody);
    }

    [Fact]
    public async Task The_reset_form_sends_a_password_reset_link()
    {
        const string address = "typed-reset-link@novacore.test";
        await _host.CreateUserAsync(address, Password);
        using var browser = new OidcFlow(_host);
        var form = await browser.Browser.GetAsync(new Uri("/account/forgot-password", UriKind.Relative), TestContext.Current.CancellationToken);

        await browser.SubmitFormAsync(form, "/account/forgot-password", new(StringComparer.Ordinal) { ["Email"] = address });

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.PasswordResetLink);
        var link = AssertLink(email, "/account/reset-password?userId=");
        Assert.Equal("Reset your password", email.Subject);
        Assert.Equal(
            $"Set a new password: <a href=\"{HtmlEncoder.Default.Encode(link)}\">Reset your password</a>. "
            + "If you didn't ask for this, ignore this email; your password stays the same.",
            email.HtmlBody);
    }

    [Fact]
    public async Task The_reset_endpoint_sends_a_password_reset_code_and_no_link()
    {
        const string address = "typed-reset-code@novacore.test";
        await _host.CreateUserAsync(address, Password);
        using var client = _host.CreateClient();

        await PostAsync(client, "/api/v1/auth/password/forgot", new { email = address });

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.PasswordResetCode);
        Assert.Null(email.Link);
        Assert.Matches("^[0-9]{8}$", email.Code);
        Assert.Equal("Your password reset code", email.Subject);
        Assert.Equal(
            $"Your code to reset your password: <strong>{email.Code}</strong>. It works once, for 15 minutes. "
            + "If you didn't ask for it, ignore this email; your password stays the same.",
            email.HtmlBody);
    }

    [Fact]
    public async Task An_invitation_carries_its_link()
    {
        const string address = "typed-invitation@novacore.test";

        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AccountInvitations>().InviteAsync(address, TestContext.Current.CancellationToken);

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.Invitation);
        var link = AssertLink(email, "/accept-invitation?token=");
        Assert.Equal("You're invited", email.Subject);
        Assert.Equal(
            $"You have been invited to an account. <a href=\"{HtmlEncoder.Default.Encode(link)}\">Accept the invitation</a>. "
            + "The link works once, for 7 days. If you didn't expect it, ignore this email.",
            email.HtmlBody);
    }

    [Fact]
    public async Task An_invitation_to_a_tenant_names_it_encoded()
    {
        const string address = "typed-tenant-invitation@novacore.test";
        const string tenant = "Ak & Oğulları <a href=\"https://evil.test\">";

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var invited = await scope.ServiceProvider.GetRequiredService<AccountInvitations>()
                .InviteAsync(address, $" {tenant} ", TestContext.Current.CancellationToken);
            Assert.True(invited.IsSuccess);
        }

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.Invitation);
        Assert.Equal(tenant, email.TenantName);
        Assert.Equal("You're invited", email.Subject);
        Assert.StartsWith($"You have been invited to {HtmlEncoder.Default.Encode(tenant)}. <a href=\"", email.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.test\">", email.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain(tenant, email.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task An_invitation_without_a_tenant_name_says_an_account(string? tenantName)
    {
        var address = $"typed-no-tenant-{(tenantName is null ? "null" : "blank")}@novacore.test";

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AccountInvitations>()
                .InviteAsync(address, tenantName, TestContext.Current.CancellationToken);
        }

        var email = await fixture.Emails.ReceiveAsync(address, AccountEmailKind.Invitation);
        Assert.Null(email.TenantName);
        Assert.StartsWith("You have been invited to an account. ", email.HtmlBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("line\r\nBcc: someone@evil.test", "break")]
    [InlineData("nul\0", "nul")]
    [InlineData(null, "long")]
    public async Task An_unusable_tenant_name_invites_nobody(string? tenantName, string label)
    {
        var address = $"typed-bad-tenant-{label}@novacore.test";

        await using var scope = _host.Services.CreateAsyncScope();
        var invited = await scope.ServiceProvider.GetRequiredService<AccountInvitations>()
            .InviteAsync(address, tenantName ?? new string('x', 201), TestContext.Current.CancellationToken);

        Assert.Equal("invitation.invalid_tenant_name", invited.Error.Code);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(address));
    }

    [Fact]
    public async Task A_sender_with_only_the_text_member_gets_the_same_email()
    {
        var sender = new TextOnlyEmailSender();
        using var cancellation = new CancellationTokenSource();

        await ((IEmailSender)sender).SendAsync(Sample(), cancellation.Token);

        Assert.Equal(("person@novacore.test", "The subject", "<p>The body</p>", cancellation.Token), Assert.Single(sender.Sent));
    }

    // A log template or an interpolated string calls ToString: whatever it prints is as public as the log.
    [Fact]
    public void Printing_an_email_reveals_its_kind_only() =>
        Assert.Equal("AccountEmail { Kind = PasswordResetCode }", Sample().ToString());

    private static AccountEmail Sample() => new()
    {
        Kind = AccountEmailKind.PasswordResetCode,
        ToEmail = "person@novacore.test",
        Subject = "The subject",
        HtmlBody = "<p>The body</p>",
        Link = "https://localhost/a-link",
        Code = "12345678"
    };

    private static string AssertLink(AccountEmail email, string path)
    {
        Assert.Null(email.Code);
        Assert.NotNull(email.Link);
        Assert.StartsWith(IdentityServerTestHost.Authority + path, email.Link, StringComparison.Ordinal);
        return email.Link;
    }

    private static async Task PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{path} answered {response.StatusCode}.");
    }

    /// <summary>A sender written for the typed member; the provider must not call the text-only one.</summary>
    public sealed class TypedEmailSender : IEmailSender
    {
        private readonly Channel<AccountEmail> _received = Channel.CreateUnbounded<AccountEmail>();

        /// <summary>Waits for the email of <paramref name="kind"/> to <paramref name="toEmail"/>, skipping any before it.</summary>
        public async Task<AccountEmail> ReceiveAsync(string toEmail, AccountEmailKind kind)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var email = await _received.Reader.ReadAsync(timeout.Token);
                if (email.Kind == kind && string.Equals(email.ToEmail, toEmail, StringComparison.Ordinal))
                    return email;
            }
        }

        public Task SendAsync(AccountEmail email, CancellationToken cancellationToken) =>
            _received.Writer.WriteAsync(email, cancellationToken).AsTask();

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The provider calls the typed member.");
    }

    // An implementation as it was before the typed member existed.
    private sealed class TextOnlyEmailSender : IEmailSender
    {
        public List<(string To, string Subject, string HtmlBody, CancellationToken Token)> Sent { get; } = [];

        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            Sent.Add((toEmail, subject, htmlBody, cancellationToken));
            return Task.CompletedTask;
        }
    }
}

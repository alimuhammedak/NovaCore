using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NovaCore.Identity.OpenIddict;
using Xunit;

namespace NovaCore.Api.Tests.IdentityServer;

/// <summary>
/// The anonymous endpoints that email an address (registration, resending the confirmation, the reset link and the
/// reset code) share a limit per recipient address on top of the per-IP one (S-6, docs/plan/RESEARCH.md R-157): a caller
/// rotating client addresses can't mail-bomb one mailbox, end its owner's outstanding reset code or fill the email queue
/// for it. The limit counts the requested address whether or not it has an account, so its 429 reveals no account.
/// </summary>
[Collection(IdentityServerTestGroup.Name)]
public sealed partial class RecipientEmailLimitTests(RecipientEmailLimitTests.Fixture fixture)
    : IClassFixture<RecipientEmailLimitTests.Fixture>
{
    private const int Limit = 3;
    private const string Password = "a long passphrase for tests";
    private const string NewPassword = "a brand new passphrase";
    private const string Forgot = "/api/v1/auth/password/forgot";

    private readonly IdentityServerTestHost _host = fixture.Host;

    public sealed class Fixture : IdentityServerFixture
    {
        public CapturingEmailSender Emails { get; } = new();

        protected override void Configure(WebApplicationBuilder builder)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Identity:EmailLimit:PermitLimit"] = Limit.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
            builder.Services.AddSingleton<IEmailSender>(Emails);
        }
    }

    [Fact]
    public async Task Requests_for_one_address_from_many_client_addresses_stop_after_the_limit_and_keep_the_last_code()
    {
        const string victim = "limit-victim@novacore.test";
        await _host.CreateUserAsync(victim, Password);

        // A new /64 for every request: neither the per-IP partition nor the /64 one counts them together.
        for (var i = 1; i <= Limit; i++)
            Assert.Equal(StatusCodes.Status202Accepted, (await PostFromAsync(Forgot, new { email = victim }, $"2001:db8:{i}::1")).Status);
        var sent = await fixture.Emails.WaitForAsync(email => string.Equals(email.To, victim, StringComparison.Ordinal), Limit);
        var lastCode = CodeIn(sent[Limit - 1]);

        var over = await PostFromAsync(Forgot, new { email = victim }, "2001:db8:99::1");
        AssertTooManyRequests(over);

        // The refused request issued no code, so the one the owner got last still works; and no further email went.
        await _host.CreateUserAsync("limit-barrier@novacore.test", Password);
        await PostFromAsync(Forgot, new { email = "limit-barrier@novacore.test" }, "2001:db8:100::1");
        await fixture.Emails.WaitForAsync(email => string.Equals(email.To, "limit-barrier@novacore.test", StringComparison.Ordinal));
        Assert.Equal(Limit, fixture.Emails.Sent.Count(email => string.Equals(email.To, victim, StringComparison.Ordinal)));

        using var client = _host.CreateClient();
        using var reset = await client.PostAsJsonAsync(new Uri("/api/v1/auth/password/reset", UriKind.Relative),
            new { email = victim, code = lastCode, newPassword = NewPassword }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
    }

    [Fact]
    public async Task An_address_without_an_account_gets_the_same_answers_as_one_with_an_account()
    {
        await _host.CreateUserAsync("limit-known@novacore.test", Password);

        var known = await AnswersAsync("limit-known@novacore.test");
        var unknown = await AnswersAsync("limit-nobody@novacore.test");

        Assert.Equal([.. Enumerable.Repeat(StatusCodes.Status202Accepted, Limit), StatusCodes.Status429TooManyRequests], known);
        Assert.Equal(known, unknown);

        async Task<int[]> AnswersAsync(string email)
        {
            var answers = new List<int>();
            for (var i = 0; i <= Limit; i++)
            {
                var response = await PostFromAsync(Forgot, new { email }, $"2001:db8:{200 + i}::1");
                answers.Add(response.Status);
                if (i == Limit)
                    AssertTooManyRequests(response);
                else
                    Assert.Empty(response.RetryAfter);
            }
            return [.. answers];
        }
    }

    [Fact]
    public async Task The_email_endpoints_share_one_limit_per_address_whatever_its_case()
    {
        const string address = "limit-shared@novacore.test";
        await CreateUnconfirmedAsync(address);

        Assert.Equal(StatusCodes.Status200OK,
            (await PostFromAsync("/api/v1/auth/resend-confirmation-email", new { email = address }, "198.51.100.1")).Status);
        Assert.Equal(StatusCodes.Status200OK,
            (await PostFromAsync("/api/v1/auth/resend-confirmation-email", new { email = address.ToUpperInvariant() }, "198.51.100.2")).Status);

        using var browser = new OidcFlow(_host);
        using (var link = await RequestResetLinkAsync(browser, "Limit-Shared@novacore.test"))
            Assert.Equal(HttpStatusCode.OK, link.StatusCode);

        AssertTooManyRequests(await PostFromAsync("/api/v1/auth/register",
            new { email = address, password = "another long passphrase", displayName = (string?)null }, "198.51.100.3"));
        using (var page = await RequestResetLinkAsync(browser, address))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, page.StatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            AssertRetryAfter(Assert.Single(page.Headers.GetValues("Retry-After")));
        }

        // Another address keeps its own budget.
        Assert.Equal(StatusCodes.Status200OK,
            (await PostFromAsync("/api/v1/auth/resend-confirmation-email", new { email = "limit-other@novacore.test" }, "198.51.100.3")).Status);
    }

    [Theory]
    [InlineData(257)]
    [InlineData(1_000_000)]
    public async Task The_reset_link_form_refuses_an_over_long_address_before_the_limit_counts_it(int length)
    {
        // An address no account can have: the account API's limit is 256 characters (AccountRequests). Counted, every
        // such value would hold a partition of the limit for its whole window, megabytes each (V6e-2).
        var email = new string('a', length - "@novacore.test".Length) + "@novacore.test";

        using var browser = new OidcFlow(_host);
        for (var i = 0; i <= Limit; i++)
        {
            using var page = await RequestResetLinkAsync(browser, email);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Enter a valid email address.", html, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(fixture.Emails.Sent, sent => string.Equals(sent.To, email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_reset_link_form_refuses_a_malformed_address_like_the_account_api()
    {
        using var browser = new OidcFlow(_host);
        using var page = await RequestResetLinkAsync(browser, "not-an-address");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Enter a valid email address.",
            await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_refusal_names_its_own_request()
    {
        const string address = "limit-instance@novacore.test";
        for (var i = 0; i < Limit; i++)
            await PostFromAsync("/api/v1/auth/resend-confirmation-email", new { email = address }, $"203.0.113.{10 + i}");

        // Two refusals on two endpoints: each 429 carries its own path and trace, not the first refusal's.
        var register = await PostFromAsync("/api/v1/auth/register",
            new { email = address, password = "another long passphrase", displayName = (string?)null }, "203.0.113.20");
        var forgot = await PostFromAsync(Forgot, new { email = address }, "203.0.113.21");

        AssertTooManyRequests(register);
        AssertTooManyRequests(forgot);
        using var first = JsonDocument.Parse(register.Body);
        using var second = JsonDocument.Parse(forgot.Body);
        Assert.Equal("/api/v1/auth/register", first.RootElement.GetProperty("instance").GetString());
        Assert.Equal(Forgot, second.RootElement.GetProperty("instance").GetString());
        Assert.NotEqual(first.RootElement.GetProperty("traceId").GetString(), second.RootElement.GetProperty("traceId").GetString(),
            StringComparer.Ordinal);
    }

    [Fact]
    public void The_limit_refuses_an_over_long_key_whatever_its_budget()
    {
        using var limit = new EmailRecipientLimit(Options.Create(new IdentityServerOptions()), TimeProvider.System);
        var longest = new string('A', EmailRecipientLimit.MaxAddressLength);

        Assert.False(limit.TryAcquire(longest + "A", out var retryAfter));
        Assert.Equal(TimeSpan.FromHours(1), retryAfter);
        Assert.True(limit.TryAcquire(longest, out _));
    }

    [Fact]
    public void A_refusal_tells_what_is_left_of_the_addresss_own_window()
    {
        var clock = new FakeTimeProvider();
        using var limit = new EmailRecipientLimit(
            Options.Create(new IdentityServerOptions { EmailLimit = new() { PermitLimit = 2, WindowSeconds = 3600 } }), clock);

        Assert.True(limit.TryAcquire("A@NOVACORE.TEST", out _));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(limit.TryAcquire("A@NOVACORE.TEST", out _));
        Assert.True(limit.TryAcquire("B@NOVACORE.TEST", out _));
        Assert.True(limit.TryAcquire("B@NOVACORE.TEST", out _));

        // Each address's window opened with its own first request, and a refusal doesn't extend it.
        Assert.False(limit.TryAcquire("A@NOVACORE.TEST", out var first));
        Assert.False(limit.TryAcquire("B@NOVACORE.TEST", out var second));
        Assert.Equal(TimeSpan.FromMinutes(50), first);
        Assert.Equal(TimeSpan.FromMinutes(60), second);

        clock.Advance(first - TimeSpan.FromSeconds(1));
        Assert.False(limit.TryAcquire("A@NOVACORE.TEST", out var last));
        Assert.Equal(TimeSpan.FromSeconds(1), last);

        // Waiting it out is enough, and the whole budget is back.
        clock.Advance(last);
        Assert.True(limit.TryAcquire("A@NOVACORE.TEST", out _));
        Assert.True(limit.TryAcquire("A@NOVACORE.TEST", out _));
        Assert.False(limit.TryAcquire("A@NOVACORE.TEST", out var next));
        Assert.Equal(TimeSpan.FromHours(1), next);
        Assert.False(limit.TryAcquire("B@NOVACORE.TEST", out _));
    }

    // PartitionedRateLimiter looks at its partitions every 100 ms of real time and drops one whose IdleDuration is over ten
    // seconds (dotnet/runtime, DefaultPartitionedRateLimiter.Heartbeat). A dropped address would start again with a whole
    // budget, so its window must not count as idle time.
    [Fact]
    public async Task An_address_keeps_its_count_while_its_window_lasts()
    {
        var clock = new ReadSignalClock();
        using var limit = new EmailRecipientLimit(
            Options.Create(new IdentityServerOptions { EmailLimit = new() { PermitLimit = 1, WindowSeconds = 3600 } }), clock);
        Assert.True(limit.TryAcquire("A@NOVACORE.TEST", out _));

        clock.Advance(TimeSpan.FromMinutes(59));
        // Only the limiter's own pass reads the clock now. It reads once per pass for a partition it keeps, and twice for one
        // it drops: the second time under the lock it drops it in, which the next request waits for.
        await clock.WaitForReadsAfterAdvanceAsync(2);

        Assert.False(limit.TryAcquire("A@NOVACORE.TEST", out var left));
        Assert.Equal(TimeSpan.FromMinutes(1), left);
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(1000, "1")]
    [InlineData(1001, "2")]
    [InlineData(3_600_000, "3600")]
    public void Retry_after_is_whole_seconds_rounded_up_and_at_least_one(int milliseconds, string expected)
    {
        var context = new DefaultHttpContext();

        EmailRecipientLimit.SetRetryAfter(context.Response, TimeSpan.FromMilliseconds(milliseconds));

        Assert.Equal(expected, context.Response.Headers.RetryAfter.ToString());
    }

    // The window is the default hour, on the real clock.
    private static void AssertRetryAfter(string value) =>
        Assert.InRange(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), 3000, 3600);

    private static void AssertTooManyRequests((int Status, string Body, string RetryAfter) response)
    {
        Assert.Equal(StatusCodes.Status429TooManyRequests, response.Status);
        AssertRetryAfter(response.RetryAfter);
        using var body = JsonDocument.Parse(response.Body);
        Assert.Equal("account.too_many_emails", body.RootElement.GetProperty("code").GetString());
    }

    private static async Task<HttpResponseMessage> RequestResetLinkAsync(OidcFlow browser, string email)
    {
        using var form = await browser.Browser.GetAsync(new Uri("/account/forgot-password", UriKind.Relative));
        return await browser.SubmitFormAsync(form, "/account/forgot-password", new(StringComparer.Ordinal) { ["Email"] = email });
    }

    // HttpClient can't choose the client address, so the request goes to TestServer directly (StrictRateLimitTests).
    private async Task<(int Status, string Body, string RetryAfter)> PostFromAsync(string path, object body, string clientIp)
    {
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body));
        var context = await _host.Server.SendAsync(http =>
        {
            http.Request.Method = HttpMethods.Post;
            http.Request.Scheme = "https";
            http.Request.Path = path;
            http.Request.ContentType = "application/json";
            http.Request.ContentLength = json.Length;
            http.Request.Body = new MemoryStream(json);
            http.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestHasBody());
            http.Connection.RemoteIpAddress = IPAddress.Parse(clientIp);
        });

        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync(TestContext.Current.CancellationToken),
            context.Response.Headers.RetryAfter.ToString());
    }

    private async Task CreateUnconfirmedAsync(string email)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var created = await users.CreateAsync(
            new ApplicationUser { UserName = email, Email = email, CreatedAtUtc = TimeProvider.System.GetUtcNow() }, Password);
        Assert.True(created.Succeeded);
    }

    private static string CodeIn(SentEmail email) => Code().Match(email.HtmlBody).Groups["code"].Value;

    [GeneratedRegex(@"<strong>(?<code>\d{8})</strong>", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Code();

    /// <summary>A fake clock that tells when its timestamp was read after the test moved it.</summary>
    private sealed class ReadSignalClock : FakeTimeProvider
    {
        private readonly Channel<long> _reads = Channel.CreateUnbounded<long>();
        private readonly long _start;

        public ReadSignalClock() => _start = base.GetTimestamp();

        public override long GetTimestamp()
        {
            var timestamp = base.GetTimestamp();
            if (timestamp != _start)
                _reads.Writer.TryWrite(timestamp);
            return timestamp;
        }

        public async Task WaitForReadsAfterAdvanceAsync(int count)
        {
            for (var read = 0; read < count; read++)
                await _reads.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private sealed class RequestHasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }
}

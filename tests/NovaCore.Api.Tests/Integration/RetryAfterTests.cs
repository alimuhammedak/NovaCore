using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace NovaCore.Api.Tests.Integration;

/// <summary>
/// A request over a rate limit gets <c>Retry-After</c> (RFC 9110 §10.2.3) when the limiter reports a time, and a host's
/// own <c>OnRejected</c> replaces the core's (D-111 (5)). The per-address email limit's header is in
/// <c>RecipientEmailLimitTests</c>.
/// </summary>
public sealed class RetryAfterTests
{
    private const string Marker = "X-Host-Rejected";
    private static readonly Uri Global = new("/global", UriKind.Relative);
    private static readonly Uri Strict = new("/strict", UriKind.Relative);
    private static readonly Uri Refused = new("/refused", UriKind.Relative);

    [Fact]
    public async Task The_global_limit_answers_429_with_retry_after_and_the_same_problem_details()
    {
        await using var host = await StartAsync(permitLimit: 1);
        using var client = host.CreateClient();
        using var first = await client.GetAsync(Global);
        using var over = await client.GetAsync(Global);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.False(first.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("60", RetryAfterOf(over));

        Assert.Equal("application/problem+json", over.Content.Headers.ContentType?.MediaType);
        var problem = await over.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.GetProperty("status").GetInt32());
        Assert.Equal("/global", problem.GetProperty("instance").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task The_strict_policy_answers_429_with_retry_after()
    {
        // The strict policy allows a tenth: one request.
        await using var host = await StartAsync(permitLimit: 10);
        using var client = host.CreateClient();
        using var first = await client.GetAsync(Strict);
        using var over = await client.GetAsync(Strict);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("60", RetryAfterOf(over));
    }

    [Theory]
    [InlineData(0, "1")]
    [InlineData(1, "1")]
    [InlineData(1000, "1")]
    [InlineData(1001, "2")]
    [InlineData(null, null)]
    public async Task Retry_after_is_the_reported_time_in_whole_seconds_rounded_up(int? milliseconds, string? expected)
    {
        TimeSpan? reported = milliseconds is { } value ? TimeSpan.FromMilliseconds(value) : null;
        await using var host = await StartAsync(permitLimit: 100, builder => builder.Services.Configure<RateLimiterOptions>(
            options => options.AddPolicy("refusing", _ => RateLimitPartition.Get("all", _ => new RefusingLimiter(reported)))));
        using var client = host.CreateClient();
        using var over = await client.GetAsync(Refused);

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal(expected, RetryAfterOf(over));
    }

    public enum Registration
    {
        ConfigureBeforeTheCore,
        ConfigureAfterTheCore,
        PostConfigureBeforeTheCore,
        PostConfigureAfterTheCore
    }

    [Theory]
    [InlineData(Registration.ConfigureBeforeTheCore)]
    [InlineData(Registration.ConfigureAfterTheCore)]
    [InlineData(Registration.PostConfigureBeforeTheCore)]
    [InlineData(Registration.PostConfigureAfterTheCore)]
    public async Task A_hosts_own_on_rejected_runs_alone_wherever_it_was_configured(Registration registration)
    {
        await using var host = await StartAsync(permitLimit: 1, builder =>
        {
            // Options run in registration order, so the front of the collection is a registration before AddCoreWeb.
            switch (registration)
            {
                case Registration.ConfigureBeforeTheCore:
                    builder.Services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<RateLimiterOptions>>(
                        new ConfigureOptions<RateLimiterOptions>(SetHostOnRejected)));
                    break;
                case Registration.ConfigureAfterTheCore:
                    builder.Services.Configure<RateLimiterOptions>(SetHostOnRejected);
                    break;
                case Registration.PostConfigureBeforeTheCore:
                    builder.Services.Insert(0, ServiceDescriptor.Singleton<IPostConfigureOptions<RateLimiterOptions>>(
                        new PostConfigureOptions<RateLimiterOptions>(Options.DefaultName, SetHostOnRejected)));
                    break;
                default:
                    builder.Services.PostConfigure<RateLimiterOptions>(SetHostOnRejected);
                    break;
            }
        });
        using var client = host.CreateClient();
        using var first = await client.GetAsync(Global);
        using var over = await client.GetAsync(Global);

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("1", Assert.Single(over.Headers.GetValues(Marker)));
        Assert.Null(RetryAfterOf(over));

        static void SetHostOnRejected(RateLimiterOptions options) => options.OnRejected = (context, _) =>
        {
            context.HttpContext.Response.Headers.Append(Marker, "1");
            return ValueTask.CompletedTask;
        };
    }

    [Fact]
    public async Task A_browser_client_of_an_allowed_origin_may_read_retry_after()
    {
        const string origin = "https://app.example.com";
        await using var host = await StartAsync(permitLimit: 1, builder => builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["Cors:AllowedOrigins:0"] = origin }));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", origin);
        using var first = await client.GetAsync(Global);
        using var over = await client.GetAsync(Global);

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("60", RetryAfterOf(over));
        Assert.Equal(origin, Assert.Single(over.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal("Retry-After", Assert.Single(over.Headers.GetValues("Access-Control-Expose-Headers")));
    }

    private static string? RetryAfterOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Retry-After", out var values) ? Assert.Single(values) : null;

    private static Task<CoreWebTestHost> StartAsync(int permitLimit, Action<WebApplicationBuilder>? configure = null) =>
        CoreWebTestHost.StartAsync(
            app =>
            {
                app.MapGet("/global", () => TypedResults.Ok()).AllowAnonymous();
                app.MapGet("/strict", () => TypedResults.Ok()).AllowAnonymous().RequireRateLimiting("strict");
                app.MapGet("/refused", () => TypedResults.Ok()).AllowAnonymous().RequireRateLimiting("refusing");
            },
            configure: builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["RateLimiting:PermitLimit"] = permitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)
                });
                configure?.Invoke(builder);
            });

    // Refuses every request and reports the given time, or none like a ConcurrencyLimiter.
    private sealed class RefusingLimiter(TimeSpan? retryAfter) : RateLimiter
    {
        public override TimeSpan? IdleDuration => null;

        public override RateLimiterStatistics? GetStatistics() => null;

        protected override RateLimitLease AttemptAcquireCore(int permitCount) => new RefusedLease(retryAfter);

        protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AttemptAcquireCore(permitCount));
    }

    private sealed class RefusedLease(TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => false;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = string.Equals(metadataName, MetadataName.RetryAfter.Name, StringComparison.Ordinal) ? retryAfter : null;
            return metadata is not null;
        }
    }
}

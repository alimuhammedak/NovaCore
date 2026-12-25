using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using NovaCore.Abstractions.Identity;
using NovaCore.AspNetCore.Auth;
using NovaCore.AspNetCore.Authorization;
using NovaCore.AspNetCore.DependencyInjection;
using NovaCore.AspNetCore.Exceptions;
using NovaCore.AspNetCore.Identity;
using NovaCore.AspNetCore.OpenApi;
using NovaCore.AspNetCore.Security;

namespace NovaCore.AspNetCore.Web;

/// <summary>
/// The web-layer composition root: forwarded headers, ProblemDetails, exception handling, the OpenAPI document, JWT
/// auth, permission authorization, rate limiting and CORS — all behind two calls. The Scalar UI is the NovaCore.Scalar
/// add-on.
/// </summary>
public static class CoreWebExtensions
{
    /// <summary>The name of the CORS policy registered by <see cref="AddCoreWeb"/>.</summary>
    public const string CorsPolicyName = "novacore";

    /// <summary>
    /// Registers the web services: ProblemDetails and the global exception handler, OpenAPI, JWT authentication,
    /// permission authorization, rate limiting, CORS, and the reverse proxies whose forwarded headers to apply
    /// (<c>ForwardedHeaders:KnownProxies</c> and <c>KnownIPNetworks</c>; none by default).
    /// </summary>
    /// <remarks>
    /// A request over a rate limit gets a 429 with a <c>Retry-After</c> in whole seconds when the limiter reports a time.
    /// A host that sets its own <c>RateLimiterOptions.OnRejected</c>, before or after this call, replaces that: its
    /// callback runs alone and writes the header itself if it wants one.
    /// </remarks>
    public static IHostApplicationBuilder AddCoreWeb(this IHostApplicationBuilder builder)
    {
        var services = builder.Services;

        // Don't advertise the server software (defence in depth).
        services.Configure<KestrelServerOptions>(options => options.AddServerHeader = false);

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

        services.AddCoreInfrastructure(); // adds ProblemDetails, the exception mapping and caching

        services.AddCoreAuthentication();
        services.AddCoreAuthorization(); // the handler behind RequirePermission(...)

        services.AddOpenApi(options =>
        {
            options.CreateSchemaReferenceId = new SchemaReferenceIds().Create;
            options
                .AddDocumentTransformer<BearerSecuritySchemeTransformer>()
                .AddOperationTransformer<AuthorizationResponsesTransformer>()
                .AddSchemaTransformer<StringValidationSchemaTransformer>()
                .AddSchemaTransformer<IntegerParameterSchemaTransformer>();
        });

        AddForwardedHeaders(services);
        AddRateLimiting(services);
        AddCors(services);

        return builder;
    }

    /// <summary>Adds the middleware that pairs with <see cref="AddCoreWeb"/>, in the order it must run.</summary>
    public static WebApplication UseCoreWeb(this WebApplication app)
    {
        // Before anything that reads the client's address or the scheme: the rate limiter, HSTS, authentication, the
        // links and cookies the handlers write. Without trusted proxies it changes nothing.
        app.UseForwardedHeaders();
        app.UseSecurityHeaders();            // defensive response headers first, so every response carries them
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        // Inside the exception handler and before authentication, where OpenIddict reads its forms: a form the reader
        // can't read becomes a 400 BadHttpRequestException, and no other InvalidDataException does (V6e-3).
        app.Use(UnreadableFormFeature.Install);

        // HSTS in non-dev. (HTTPS redirection is intentionally left to the gateway/host so the in-memory
        // test server and plain-HTTP local runs keep working; enable UseHttpsRedirection at the edge.)
        if (!app.Environment.IsDevelopment())
            app.UseHsts();

        // The OpenAPI document, in Development only. The Scalar UI over it is the NovaCore.Scalar add-on (MapCoreScalar).
        if (app.Environment.IsDevelopment())
            app.MapOpenApi().AllowAnonymous();

        app.UseCors(CorsPolicyName);
        app.UseRateLimiter();

        app.UseAuthentication();
        app.UseAuthorization();

        return app;
    }

    // Configuration is read when the options are first built, not here: values layered in after CreateBuilder (e.g. by
    // WebApplicationFactory) still apply, and invalid values fail on start (docs/plan/RESEARCH.md R-048).
    private static void AddForwardedHeaders(IServiceCollection services)
    {
        services.AddOptions<TrustedProxiesOptions>()
            .BindConfiguration(TrustedProxiesOptions.SectionName)
            .Validate(proxies => proxies.KnownProxies.All(TrustedProxiesOptions.IsAddress),
                "ForwardedHeaders:KnownProxies entries must be IP addresses, such as 10.0.0.1 or fd00::1.")
            .Validate(proxies => proxies.KnownIPNetworks.All(TrustedProxiesOptions.IsNetwork),
                "ForwardedHeaders:KnownIPNetworks entries must be networks in CIDR notation, such as 10.0.0.0/8, without "
                + "host bits set.")
            .ValidateOnStart();

        // Only the client's address and the scheme: X-Forwarded-Host could rewrite the host, which no handler needs (the
        // public URL is Jwt:Authority). Empty: left as the framework has it (no headers applied), which also keeps
        // ASPNETCORE_FORWARDEDHEADERS_ENABLED working (docs/plan/RESEARCH.md R-078).
        services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<TrustedProxiesOptions>>((options, proxies) =>
        {
            if (proxies.Value.IsEmpty)
                return;

            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            // The configured proxies replace the framework's loopback defaults.
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var proxy in proxies.Value.KnownProxies)
                options.KnownProxies.Add(IPAddress.Parse(proxy));
            foreach (var network in proxies.Value.KnownIPNetworks)
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        });
    }

    private static void AddRateLimiting(IServiceCollection services)
    {
        services.AddOptions<RateLimitingOptions>()
            .BindConfiguration(RateLimitingOptions.SectionName)
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<RateLimitingOptions>, RateLimitingOptionsValidator>());

        services.AddRateLimiter(options => options.RejectionStatusCode = StatusCodes.Status429TooManyRequests);

        // After every Configure, and only when the host set none: its OnRejected wins wherever it was configured, and
        // runs alone. A policy with an OnRejected of its own (IRateLimiterPolicy) wins for its endpoints (the middleware).
        services.PostConfigure<RateLimiterOptions>(options => options.OnRejected ??= SetRetryAfter);

        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitingOptions>>((options, limits) =>
        {
            var permitLimit = limits.Value.PermitLimit;
            var window = TimeSpan.FromSeconds(limits.Value.WindowSeconds);

            // Global fixed-window limiter partitioned by client (ClientPartition: an IPv4 address or an IPv6 /64).
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: ClientPartition(httpContext.Connection.RemoteIpAddress),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = window,
                        QueueLimit = 0
                    }));

            // Opt-in stricter policy for sensitive endpoints: .RequireRateLimiting("strict"). Also partitioned by
            // caller IP: an unpartitioned limiter is one shared counter, so a single client could lock everyone out.
            options.AddPolicy("strict", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: ClientPartition(httpContext.Connection.RemoteIpAddress),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, permitLimit / 10),
                        Window = window,
                        QueueLimit = 0
                    }));
        });
    }

    // Retry-After in whole seconds, rounded up so a client that waits it out isn't early, and at least 1 (RFC 9110
    // §10.2.3). .NET 10's fixed-window limiter reports its whole window, the longest the wait can be; .NET 11's reports
    // what is left of it. A limiter that can't tell (ConcurrencyLimiter) reports nothing, and the 429 has no header. The
    // body stays the status code pages' ProblemDetails.
    private static ValueTask SetRetryAfter(OnRejectedContext context, CancellationToken cancellationToken)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            var seconds = Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds));
            context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        return ValueTask.CompletedTask;
    }

    // The rate limits' partition of a client address. An IPv6 client counts by its /64: one site gets a /64 or more
    // (RFC 6177), and SLAAC lets a host pick any interface identifier in it (RFC 4862, RFC 8981), so a partition per
    // address would let one client rotate through 2^64 of them. An IPv4 client a dual-mode socket reports as
    // ::ffff:a.b.c.d counts as a.b.c.d: its /64 would be every IPv4 client at once (S-6, docs/plan/RESEARCH.md R-157).
    internal static string ClientPartition(IPAddress? address)
    {
        if (address is null)
            return "anonymous";
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4().ToString();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            return address.ToString();

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }

    private static void AddCors(IServiceCollection services)
    {
        services.AddOptions<CorsOriginsOptions>()
            .BindConfiguration(CorsOriginsOptions.SectionName)
            .Validate(
                cors => cors.AllowedOrigins.All(CorsOriginsOptions.IsOrigin),
                "Cors:AllowedOrigins entries must be origins such as https://app.example.com: scheme and host (and port), "
                + "no path, no trailing slash and no '*'.")
            .ValidateOnStart();

        services.AddCors();

        services.AddOptions<CorsOptions>().Configure<IOptions<CorsOriginsOptions>, IHostEnvironment>((options, cors, environment) =>
            options.AddPolicy(CorsPolicyName, policy =>
            {
                // A script of another origin reads only the safelisted response headers and the ones named here (Fetch).
                policy.WithExposedHeaders(HeaderNames.RetryAfter);

                var origins = cors.Value.AllowedOrigins;
                if (origins.Length > 0)
                    policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
                else if (environment.IsDevelopment())
                    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();

                // Otherwise the policy allows no origin: a deployment names its origins or gets no cross-origin access.
            }));
    }
}

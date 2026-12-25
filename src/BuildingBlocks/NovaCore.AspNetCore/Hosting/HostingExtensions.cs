using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;

namespace NovaCore.AspNetCore.Hosting;

/// <summary>
/// The NovaCore take on Aspire's "ServiceDefaults": one call wires health checks and resilient HttpClients. Logging
/// and observability are add-ons: <c>AddCoreLogging</c> (NovaCore.Serilog) and <c>AddCoreObservability</c>
/// (NovaCore.OpenTelemetry).
/// </summary>
public static class HostingExtensions
{
    /// <summary>
    /// Adds the health checks (see <see cref="AddCoreHealthChecks"/>) and the standard resilience handler on every
    /// HttpClient. A POST or a PATCH is never retried: the API may have carried out the first one already.
    /// </summary>
    public static IHostApplicationBuilder AddCoreDefaults(this IHostApplicationBuilder builder)
    {
        builder.AddCoreHealthChecks();

        // Every outbound HttpClient gets standard retry/circuit-breaker/timeout behaviour. The handler's own default
        // retries every method, so a mail or payment API that took a POST but answered slowly would get it twice. PUT and
        // DELETE stay retried: they are idempotent (RFC 9110 §9.2.2), which DisableForUnsafeHttpMethods doesn't look at.
        builder.Services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler(options =>
            options.Retry.DisableFor(HttpMethod.Post, HttpMethod.Patch)));

        return builder;
    }

    /// <summary>Adds the health-check services with a liveness check tagged <c>live</c>.</summary>
    public static IHostApplicationBuilder AddCoreHealthChecks(this IHostApplicationBuilder builder)
    {
        builder.Services.AddHealthChecks()
            // Liveness: the process is up. Tagged "live" so /alive can filter to just this.
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"]);

        return builder;
    }

    /// <summary>
    /// In Development, maps <c>/health</c> (readiness — all checks, including each module database) and <c>/alive</c>
    /// (liveness — tagged "live"). Other environments get neither: a host that needs probes there maps its own.
    /// </summary>
    public static IEndpointRouteBuilder MapDefaultEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // The endpoints reveal the app's state and every /health request reaches every database, so they stay out of
        // non-Development environments (docs/plan/DECISIONS.md D-022). A production host can map its own, e.g. behind
        // a check on ConnectionInfo.LocalPort; RequireHost alone trusts the spoofable Host header (R-049).
        if (!endpoints.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
            return endpoints;

        // Probes don't sign in.
        endpoints.MapHealthChecks("/health").AllowAnonymous();

        endpoints.MapHealthChecks("/alive", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("live")
        }).AllowAnonymous();

        return endpoints;
    }
}

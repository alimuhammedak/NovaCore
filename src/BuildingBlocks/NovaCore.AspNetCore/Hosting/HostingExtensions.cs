using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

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

    /// <summary>
    /// Adds the health-check services with a liveness check tagged <c>live</c>, and the validated
    /// <c>HealthChecks:ProbePort</c> that <see cref="UseCoreProbes"/> reads.
    /// </summary>
    public static IHostApplicationBuilder AddCoreHealthChecks(this IHostApplicationBuilder builder)
    {
        builder.Services.AddHealthChecks()
            // Liveness: the process is up. Tagged "live" so /alive can filter to just this.
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"]);

        builder.Services.AddOptions<ProbeOptions>()
            .BindConfiguration(ProbeOptions.SectionName)
            .ValidateOnStart();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ProbeOptions>, ProbeOptionsValidator>());

        return builder;
    }

    /// <summary>
    /// In Development, maps <c>/health</c> (readiness — all checks, including each module database) and <c>/alive</c>
    /// (liveness — tagged "live"). Other environments get neither; <see cref="UseCoreProbes"/> answers them there, on a
    /// port of their own.
    /// </summary>
    public static IEndpointRouteBuilder MapDefaultEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // The endpoints reveal the app's state and every /health request reaches every database, so they stay out of
        // non-Development environments (docs/plan/DECISIONS.md D-022). UseCoreProbes serves those.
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

    /// <summary>
    /// Answers an orchestrator's probes in every environment, on the management port <c>HealthChecks:ProbePort</c> only:
    /// <c>/health</c> (readiness, every check, each module database included) and <c>/alive</c> (liveness, tagged
    /// "live"), without signing in. Without the setting, the default, it does nothing. Needs
    /// <see cref="AddCoreDefaults"/> or <see cref="AddCoreHealthChecks"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Call it before <c>UseCoreWeb</c>, which asks an unmatched path for a signed-in caller.</item>
    /// <item>The host must listen on the port as well, e.g. <c>ASPNETCORE_HTTP_PORTS=8080;8081</c>. A value that isn't a
    /// port (1 to 65535) stops the host at startup.</item>
    /// <item>With <c>AllowedHosts</c> restricted, a probe that calls the pod by its address must send an allowed
    /// <c>Host</c> header, or it gets a 400.</item>
    /// <item>Keep the port inside the cluster. It is told by the connection's local port, which a client can't choose the
    /// way it does the <c>Host</c> header; the rest of the application answers on it too.</item>
    /// </list>
    /// </remarks>
    /// <param name="app">The application.</param>
    /// <returns><paramref name="app"/>, for chaining.</returns>
    public static WebApplication UseCoreProbes(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Services.GetRequiredService<IOptions<ProbeOptions>>().Value.ProbePort is not { } port)
            return app;

        app.UseHealthChecks("/health", port, new HealthCheckOptions());
        app.UseHealthChecks("/alive", port, new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("live")
        });
        return app;
    }
}

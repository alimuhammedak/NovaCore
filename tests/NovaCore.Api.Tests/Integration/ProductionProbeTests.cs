using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NovaCore.AspNetCore.Hosting;
using Xunit;

namespace NovaCore.Api.Tests.Integration;

/// <summary>
/// <c>UseCoreProbes</c> outside Development, on a real Kestrel with two ports: the probes answer on
/// <c>HealthChecks:ProbePort</c> and nowhere else, whatever the <c>Host</c> header says, and are off without the setting.
/// </summary>
public class ProductionProbeTests
{
    [Theory]
    [InlineData("/health", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/alive", HttpStatusCode.OK)]
    public async Task The_probes_answer_on_the_management_port_only(string path, HttpStatusCode expected)
    {
        var (publicPort, probePort) = (FreePort(), FreePort());
        await using var app = await StartAsync(probePort.ToString(System.Globalization.CultureInfo.InvariantCulture), publicPort, probePort);
        using var client = new HttpClient();

        // The failing readiness check shows in /health, and not in /alive.
        Assert.Equal(expected, await StatusAsync(client, probePort, path, host: null));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, publicPort, path, host: null));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, publicPort, path, host: $"localhost:{probePort}"));
    }

    [Fact]
    public async Task Without_a_probe_port_nothing_answers()
    {
        var port = FreePort();
        await using var app = await StartAsync(probePort: null, port);
        using var client = new HttpClient();

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, port, "/health", host: null));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, port, "/alive", host: null));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    public async Task A_probe_port_that_is_not_a_port_stops_the_host(string probePort)
    {
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
        {
            await using var app = await StartAsync(probePort, FreePort());
        });

        Assert.Contains("ProbePort", exception.Message, StringComparison.Ordinal);
    }

    private static async Task<WebApplication> StartAsync(string? probePort, params int[] ports)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls([.. ports.Select(port => $"http://127.0.0.1:{port}")]);
        builder.Configuration.AddInMemoryCollection([new("HealthChecks:ProbePort", probePort)]);
        builder.AddCoreHealthChecks();
        builder.Services.AddHealthChecks().AddCheck("database", () => HealthCheckResult.Unhealthy(), ["ready"]);

        var app = builder.Build();
        try
        {
            app.UseCoreProbes();
            app.MapDefaultEndpoints();
            await app.StartAsync(TestContext.Current.CancellationToken);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, int port, string path, string? host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://127.0.0.1:{port}{path}"));
        request.Headers.Host = host;
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

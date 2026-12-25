using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using NovaCore.AspNetCore.Hosting;
using Xunit;

namespace NovaCore.Api.Tests.Unit;

/// <summary>
/// What <c>AddCoreDefaults</c> repeats on every HttpClient: a request whose method is idempotent, never a POST or a PATCH,
/// which a slow API may have carried out already. A client whose API recognizes a repeated request turns it back on.
/// </summary>
public class HttpResilienceTests
{
    private const int Tries = 4; // The request and the standard handler's three retries.

    [Theory]
    [InlineData("POST", 1)]
    [InlineData("PATCH", 1)]
    [InlineData("GET", Tries)]
    [InlineData("PUT", Tries)]
    [InlineData("DELETE", Tries)]
    public async Task Only_a_request_with_an_idempotent_method_is_retried(string method, int expected)
    {
        using var api = new UnavailableApi();

        await SendAsync(api, method, configureClient: null);

        Assert.Equal(expected, api.Requests);
    }

    [Fact]
    public async Task One_client_can_turn_the_retry_of_a_POST_back_on()
    {
        using var api = new UnavailableApi();

        // RemoveAllResilienceHandlers does the same, but is experimental (EXTEXP0001).
        await SendAsync(api, "POST", client => client
            .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Remove(handlers.OfType<ResilienceHandler>().Single()))
            .AddStandardResilienceHandler());

        Assert.Equal(Tries, api.Requests);
    }

    private static async Task SendAsync(UnavailableApi api, string method, Action<IHttpClientBuilder>? configureClient)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddCoreDefaults();
        // No waiting between the tries.
        builder.Services.PostConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);
        var client = builder.Services.AddHttpClient("api").ConfigurePrimaryHttpMessageHandler(() => api);
        configureClient?.Invoke(client);
        using var host = builder.Build();

        using var http = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("api");
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri("https://api.example/things"));
        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    private sealed class UnavailableApi : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}

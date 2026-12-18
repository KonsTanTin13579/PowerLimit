using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using PowerLimit.Api.Telemetry;

namespace PowerLimit.Tests;

public class HealthCheckTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            // HTTP-проверки изолированы от настоящего брокера и БД разработчика.
            var receiver = services.Single(s => s.ServiceType == typeof(IHostedService)
                && s.ImplementationType == typeof(MqttReceiver));
            services.Remove(receiver);
        })).CreateClient();

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health")]
    public async Task Health_ReturnsHealthy(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Info_ReturnsServiceName()
    {
        var response = await _client.GetAsync("/api/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PowerLimit API", body.GetProperty("name").GetString());
    }
}

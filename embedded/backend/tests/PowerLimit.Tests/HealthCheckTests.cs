using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using PowerLimit.Api.Telemetry;

namespace PowerLimit.Tests;

public class HealthCheckTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly string Token = Guid.NewGuid().ToString("N");
    private readonly HttpClient _client = factory.WithWebHostBuilder(builder =>
        builder.UseSetting("Settings:Token", Token).ConfigureTestServices(services =>
        {
            // HTTP-проверки изолированы от настоящего брокера и БД разработчика.
            var receiver = services.Single(s => s.ServiceType == typeof(IHostedService)
                && s.ImplementationType == typeof(MqttReceiver));
            services.Remove(receiver);
            services.AddSingleton(_ => NpgsqlDataSource.Create(
                "Host=127.0.0.1;Port=1;Database=unavailable;Username=test;Timeout=1"));
        })).CreateClient();

    [Fact]
    public async Task Health_WhenDatabaseIsUnavailable_LivenessSucceedsAndReadinessFails()
    {
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health/live")).StatusCode);
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var postgres = body.GetProperty("checks").GetProperty("postgres");
        Assert.Equal("Unhealthy", postgres.GetProperty("status").GetString());
        Assert.DoesNotContain("127.0.0.1", postgres.GetRawText());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    public async Task Settings_RejectMissingOrIncorrectToken(string? token)
    {
        if (token != null)
            _client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var response = await _client.PutAsJsonAsync("/api/settings", new { limitA = 10 });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Settings_AuthorizedRequestRejectsInvalidLimit(double limitA)
    {
        _client.DefaultRequestHeaders.Authorization = new("Bearer", Token);
        var response = await _client.PutAsJsonAsync("/api/settings", new { limitA });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/history?limit=0")]
    [InlineData("/api/history?status=invalid")]
    [InlineData("/api/history?from=2026-03-02&to=2026-03-01")]
    [InlineData("/api/history?beforeId=-1")]
    [InlineData("/api/history/warnings?limit=1001")]
    [InlineData("/api/history/warnings?beforeId=0")]
    public async Task History_InvalidFilterReturnsBadRequest(string url)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync(url)).StatusCode);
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

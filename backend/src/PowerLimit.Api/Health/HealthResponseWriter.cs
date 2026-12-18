using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace PowerLimit.Api.Health;

/// <summary>
/// Отдаёт результат healthcheck в JSON, чтобы было видно состояние каждой проверки, а не только общее.
/// </summary>
public static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.ToDictionary(
                e => e.Key,
                e => new
                {
                    status = e.Value.Status.ToString(),
                    durationMs = e.Value.Duration.TotalMilliseconds,
                    description = e.Value.Exception is null ? e.Value.Description : null,
                    error = e.Value.Exception is null ? null : "Проверка недоступна",
                }),
        };

        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
    }
}

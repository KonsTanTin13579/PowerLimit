using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace PowerLimit.Api.Health;

public sealed class PostgresHealthCheck(NpgsqlDataSource db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken token)
    {
        await using var command = db.CreateCommand("SELECT 1");
        await command.ExecuteScalarAsync(token);
        return HealthCheckResult.Healthy();
    }
}

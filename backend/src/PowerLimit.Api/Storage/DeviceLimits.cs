using Npgsql;

namespace PowerLimit.Api.Storage;

public sealed class DeviceLimits(NpgsqlDataSource db, string deviceId, double defaultLimit)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    // Ноль означает, что сохранённая настройка ещё не загружена.
    private double cachedLimit;

    public async Task<double> GetAsync(CancellationToken token)
    {
        var current = Volatile.Read(ref cachedLimit);
        if (current > 0)
            return current;

        await gate.WaitAsync(token);
        try
        {
            if (cachedLimit == 0)
                await LoadAsync(token);
            return cachedLimit;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        await using var schema = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS device_settings (
                device_id text PRIMARY KEY,
                limit_a double precision NOT NULL CHECK (limit_a > 0 AND limit_a < 'Infinity'::double precision)
            )
            """);
        await schema.ExecuteNonQueryAsync(token);
        await using var query = db.CreateCommand("SELECT limit_a FROM device_settings WHERE device_id = $1");
        query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        var value = (double?)await query.ExecuteScalarAsync(token) ?? defaultLimit;
        Volatile.Write(ref cachedLimit, value);
    }

    public async Task SetAsync(double limit, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (cachedLimit == 0)
                await LoadAsync(token);
            await using var command = db.CreateCommand("""
                INSERT INTO device_settings (device_id, limit_a) VALUES ($1, $2)
                ON CONFLICT (device_id) DO UPDATE SET limit_a = EXCLUDED.limit_a
                """);
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
            command.Parameters.Add(new NpgsqlParameter<double> { TypedValue = limit });
            await command.ExecuteNonQueryAsync(token);
            Volatile.Write(ref cachedLimit, limit);
        }
        finally
        {
            gate.Release();
        }
    }
}

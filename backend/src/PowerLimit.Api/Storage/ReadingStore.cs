using Npgsql;
using NpgsqlTypes;
using PowerLimit.Api.Telemetry;

namespace PowerLimit.Api.Storage;

public sealed partial class ReadingStore(NpgsqlDataSource db)
{
    public async Task InitializeAsync(CancellationToken token)
    {
        foreach (var script in new[] { "sql/001_telemetry.sql", "sql/002_load_warnings.sql" })
        {
            using var resource = typeof(ReadingStore).Assembly.GetManifestResourceStream(script)
                ?? throw new InvalidOperationException($"Отсутствует схема {script}");
            using var reader = new StreamReader(resource);
            await using var command = db.CreateCommand(await reader.ReadToEndAsync(token));
            await command.ExecuteNonQueryAsync(token);
        }
    }

    public async Task<bool> InsertAsync(string deviceId, DeviceReading reading, double limitA, CancellationToken token)
    {
        await using var connection = await db.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = new NpgsqlCommand("""
            INSERT INTO telemetry_readings (device_id, received_at, status, current_rms_a, error_code)
            VALUES ($1, $2, $3, $4, $5)
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = reading.ReceivedAt });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = reading.Status });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Double, Value = (object?)reading.CurrentRmsA ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)reading.ErrorCode ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(token);
        if (reading.CurrentRmsA is double current)
            await ApplyWarningThresholdsAsync(connection, transaction, deviceId, reading.ReceivedAt, current, limitA, token);
        var active = await IsWarningActiveAsync(connection, deviceId, token);
        await transaction.CommitAsync(token);
        return active;
    }

    public async Task<HistoryPage> ReadHistoryAsync(string deviceId, DateTimeOffset? from, DateTimeOffset? to,
        string? status, long? beforeId, int limit, CancellationToken token)
    {
        await using var command = db.CreateCommand("""
            SELECT id, received_at, status, current_rms_a, error_code
            FROM telemetry_readings
            WHERE device_id = $1
              AND ($2::timestamptz IS NULL OR received_at >= $2)
              AND ($3::timestamptz IS NULL OR received_at < $3)
              AND ($4::text IS NULL OR status = $4)
              AND ($5::bigint IS NULL OR (received_at, id) < (
                  SELECT received_at, id FROM telemetry_readings WHERE id = $5 AND device_id = $1))
            ORDER BY received_at DESC, id DESC
            LIMIT $6
            """);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)from?.ToUniversalTime() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)to?.ToUniversalTime() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)status ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)beforeId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit + 1 });

        var items = new List<HistoryItem>(limit);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            if (items.Count == limit)
                return new HistoryPage(items, items[^1].Id);
            items.Add(new HistoryItem(reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetDouble(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }
        return new HistoryPage(items, null);
    }

    public async Task<DeviceReading?> LatestAsync(string deviceId, CancellationToken token)
    {
        await using var command = db.CreateCommand("""
            SELECT status, current_rms_a, error_code, received_at FROM telemetry_readings
            WHERE device_id = $1 ORDER BY received_at DESC, id DESC LIMIT 1
            """);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;
        return new DeviceReading(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDouble(1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3));
    }
}

public sealed record HistoryItem(long Id, DateTimeOffset ReceivedAt, string Status, double? CurrentRmsA, string? ErrorCode);
public sealed record HistoryPage(IReadOnlyList<HistoryItem> Items, long? NextBeforeId);

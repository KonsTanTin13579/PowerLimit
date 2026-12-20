using Npgsql;
using NpgsqlTypes;

namespace PowerLimit.Api.Storage;

public sealed partial class ReadingStore
{
    private static async Task ApplyWarningThresholdsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string deviceId, DateTimeOffset receivedAt, double current, double limitA, CancellationToken token)
    {
        // Сравниваем десятичные значения, чтобы точно обработать границы 80% и 75%.
        await using var command = new NpgsqlCommand("""
            WITH sample AS (
                SELECT $3::double precision::text::numeric AS amps, $4::double precision::text::numeric AS lim
            ), opened AS (
                INSERT INTO load_warnings (device_id, opened_at, opened_current_a, opened_limit_a)
                SELECT $1, $2, $3, $4 FROM sample WHERE amps >= lim * 0.80
                ON CONFLICT (device_id) WHERE closed_at IS NULL DO NOTHING
            )
            UPDATE load_warnings SET closed_at = $2, closed_current_a = $3, closed_limit_a = $4
            FROM sample WHERE device_id = $1 AND closed_at IS NULL AND amps < lim * 0.75
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = receivedAt });
        command.Parameters.Add(new NpgsqlParameter<double> { TypedValue = current });
        command.Parameters.Add(new NpgsqlParameter<double> { TypedValue = limitA });
        await command.ExecuteNonQueryAsync(token);
    }

    public async Task<bool> IsWarningActiveAsync(string deviceId, CancellationToken token)
    {
        await using var connection = await db.OpenConnectionAsync(token);
        return await IsWarningActiveAsync(connection, deviceId, token);
    }

    private static async Task<bool> IsWarningActiveAsync(NpgsqlConnection connection, string deviceId, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT FROM load_warnings WHERE device_id = $1 AND closed_at IS NULL)
            """, connection);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        return (bool)(await command.ExecuteScalarAsync(token))!;
    }

    public async Task<WarningPage> WarningHistoryAsync(string deviceId, long? beforeId, int limit, CancellationToken token)
    {
        await using var command = db.CreateCommand("""
            SELECT id, opened_at, opened_current_a, opened_limit_a, closed_at, closed_current_a, closed_limit_a
            FROM load_warnings WHERE device_id = $1 AND ($2::bigint IS NULL OR id < $2)
            ORDER BY id DESC LIMIT $3
            """);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = deviceId });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)beforeId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit + 1 });
        await using var reader = await command.ExecuteReaderAsync(token);
        var items = new List<LoadWarning>();
        while (await reader.ReadAsync(token))
        {
            if (items.Count == limit)
                return new WarningPage(items, items[^1].Id);
            items.Add(new LoadWarning(reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetDouble(2), reader.GetDouble(3), reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetDouble(5), reader.IsDBNull(6) ? null : reader.GetDouble(6)));
        }
        return new WarningPage(items, null);
    }
}

public sealed record LoadWarning(long Id, DateTimeOffset OpenedAt, double OpenedCurrentA, double OpenedLimitA,
    DateTimeOffset? ClosedAt, double? ClosedCurrentA, double? ClosedLimitA);

public sealed record WarningPage(IReadOnlyList<LoadWarning> Items, long? NextBeforeId);

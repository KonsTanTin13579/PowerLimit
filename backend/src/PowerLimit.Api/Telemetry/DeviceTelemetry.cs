using PowerLimit.Api.Storage;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerLimit.Api.Telemetry;

public sealed record DeviceReading(string Status, double? CurrentRmsA, string? ErrorCode, DateTimeOffset ReceivedAt);

public sealed record DeviceState(string DeviceId, string Connection, DateTimeOffset? ReceivedAt,
    string? ErrorCode, double? CurrentRmsA, double LimitA, double? LoadPercent, double? ReserveA, bool WarningActive)
{
    public static DeviceState Calculate(string deviceId, DeviceReading? reading, double limitA, bool warningActive,
        DateTimeOffset now)
    {
        var connection = reading is null ? "unknown"
            : now - reading.ReceivedAt > TimeSpan.FromSeconds(10) ? "offline" : "online";
        var current = connection == "online" ? reading?.CurrentRmsA : null;
        var percent = current / limitA * 100;
        return new DeviceState(deviceId, connection, reading?.ReceivedAt,
            connection == "online" ? reading?.ErrorCode : null, current, limitA,
            percent is double p && double.IsFinite(p) ? p : null, limitA - current, warningActive);
    }
}

public sealed class DeviceTelemetry(TimeProvider clock, string deviceId, ReadingStore storage, DeviceLimits limits)
{
    public string DeviceId => deviceId;

    public const string Subscription = "powerlimit/v1/devices/+/telemetry";
    private sealed record Snapshot(DeviceReading? Reading, bool WarningActive);
    private Snapshot latest = new(null, false);

    private sealed record Packet(
        [property: JsonPropertyName("device_id")] string? DeviceId,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("current_rms_a")] double? Current,
        [property: JsonPropertyName("error_code")] string? Error);

    public async Task RestoreAsync(CancellationToken token)
    {
        await storage.InitializeAsync(token);
        var reading = await storage.LatestAsync(deviceId, token);
        var active = await storage.IsWarningActiveAsync(deviceId, token);
        Volatile.Write(ref latest, new Snapshot(reading, active));
    }

    public async Task<bool> TryAcceptAsync(string topic, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        if (payload.Length is 0 or > 1024 || topic != $"powerlimit/v1/devices/{deviceId}/telemetry")
            return false;

        Packet? packet;
        try
        {
            packet = JsonSerializer.Deserialize<Packet>(payload.Span);
        }
        catch (JsonException)
        {
            return false;
        }

        if (packet is null || packet.DeviceId != deviceId)
            return false;

        var valid = packet.Status switch
        {
            "ok" => packet.Current is >= 0 and <= double.MaxValue && packet.Error is null,
            "error" => packet.Current is null && packet.Error is { Length: <= 64 }
                && !string.IsNullOrWhiteSpace(packet.Error) && !packet.Error.Any(char.IsControl),
            _ => false
        };
        if (!valid)
            return false;

        var reading = new DeviceReading(packet.Status!, packet.Current, packet.Error, clock.GetUtcNow());
        var active = await storage.InsertAsync(deviceId, reading, await limits.GetAsync(token), token);
        Volatile.Write(ref latest, new Snapshot(reading, active));
        return true;
    }

    public DeviceState Read(double limitA)
    {
        var snapshot = Volatile.Read(ref latest);
        return DeviceState.Calculate(deviceId, snapshot.Reading, limitA, snapshot.WarningActive, clock.GetUtcNow());
    }
}

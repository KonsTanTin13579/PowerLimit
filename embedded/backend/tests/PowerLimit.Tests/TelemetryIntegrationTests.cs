using System.Text.Json;
using Npgsql;
using PowerLimit.Api.Storage;
using PowerLimit.Api.Telemetry;

namespace PowerLimit.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("POWERLIMIT_TEST_POSTGRES")))
            Skip = "Для проверки SQL задайте POWERLIMIT_TEST_POSTGRES (см. README).";
    }
}

public sealed class TelemetryIntegrationTests
{
    private const string DeviceId = "test-device";
    private const string Topic = $"powerlimit/v1/devices/{DeviceId}/telemetry";
    private readonly TestClock clock = new();

    // Все команды одного теста используют один сеанс с собственной временной схемой.
    private static NpgsqlDataSource CreateDataSource()
    {
        var options = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("POWERLIMIT_TEST_POSTGRES"))
        {
            SearchPath = "pg_temp",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = 1,
            NoResetOnClose = true,
            Multiplexing = false
        };
        return NpgsqlDataSource.Create(options.ConnectionString);
    }

    [PostgresFact]
    public async Task Warning_OpensOnceAtEightyPercent_ClosesOnlyBelowSeventyFive()
    {
        await using var db = CreateDataSource();
        var store = new ReadingStore(db);
        var limits = new DeviceLimits(db, DeviceId, 16);
        var telemetry = new DeviceTelemetry(clock, DeviceId, store, limits);
        await telemetry.RestoreAsync(default);

        await SendCurrentAsync(telemetry, 12.79);
        Assert.False(telemetry.Read(16).WarningActive);
        await SendCurrentAsync(telemetry, 12.8);
        var opened = clock.GetUtcNow();
        Assert.True(telemetry.Read(16).WarningActive);

        foreach (var current in new[] { 13, 12.4, 12.8, 12 })
        {
            await SendCurrentAsync(telemetry, current);
            Assert.True(telemetry.Read(16).WarningActive);
        }

        await SendCurrentAsync(telemetry, 11.99);
        Assert.False(telemetry.Read(16).WarningActive);
        var warning = Assert.Single((await store.WarningHistoryAsync(DeviceId, null, 10, default)).Items);
        Assert.Equal(opened, warning.OpenedAt);
        Assert.Equal(12.8, warning.OpenedCurrentA);
        Assert.Equal(clock.GetUtcNow(), warning.ClosedAt);
        Assert.Equal(11.99, warning.ClosedCurrentA);
    }

    [PostgresFact]
    public async Task Warning_SurvivesErrorOfflineAndRestore_ThenReopensWithSavedLimit()
    {
        await using var db = CreateDataSource();
        var store = new ReadingStore(db);
        var limits = new DeviceLimits(db, DeviceId, 16);
        var telemetry = new DeviceTelemetry(clock, DeviceId, store, limits);
        await telemetry.RestoreAsync(default);
        await limits.SetAsync(10, default);
        await SendCurrentAsync(telemetry, 8);
        Assert.True(telemetry.Read(10).WarningActive);

        clock.Advance(1);
        var error = JsonSerializer.SerializeToUtf8Bytes(new { device_id = DeviceId, status = "error", error_code = "adc_read_failed" });
        Assert.True(await telemetry.TryAcceptAsync(Topic, error, default));
        Assert.Null(telemetry.Read(10).CurrentRmsA);
        Assert.True(telemetry.Read(10).WarningActive);
        clock.Advance(11);

        var restoredLimits = new DeviceLimits(db, DeviceId, 16);
        var restored = new DeviceTelemetry(clock, DeviceId, store, restoredLimits);
        await restored.RestoreAsync(default);
        var limit = await restoredLimits.GetAsync(default);
        Assert.Equal(10, limit);
        Assert.Equal("offline", restored.Read(limit).Connection);
        Assert.True(restored.Read(limit).WarningActive);
        await SendCurrentAsync(restored, 7.5);
        Assert.True(restored.Read(limit).WarningActive);
        await SendCurrentAsync(restored, 0);
        Assert.Equal(0d, restored.Read(limit).LoadPercent);
        Assert.False(restored.Read(limit).WarningActive);
        await SendCurrentAsync(restored, 8);

        var events = await store.WarningHistoryAsync(DeviceId, null, 10, default);
        Assert.Equal(2, events.Items.Count);
        Assert.Null(events.Items[0].ClosedAt);
        Assert.Equal(10, events.Items[0].OpenedLimitA);
        Assert.Equal(0d, events.Items[1].ClosedCurrentA);
    }

    [PostgresFact]
    public async Task History_PaginatesEqualTimestampsAndKeepsDevicesSeparate()
    {
        await using var db = CreateDataSource();
        var store = new ReadingStore(db);
        await store.InitializeAsync(default);
        foreach (var amps in new double[] { 13, 0, 14, 0 })
            await store.InsertAsync(DeviceId, new DeviceReading("ok", amps, null, clock.GetUtcNow()), 16, default);
        await store.InsertAsync("another", new DeviceReading("ok", 15, null, clock.GetUtcNow()), 16, default);

        var first = await store.ReadHistoryAsync(DeviceId, null, null, "ok", null, 2, default);
        Assert.Equal(new double?[] { 0, 14 }, first.Items.Select(x => x.CurrentRmsA));
        Assert.Equal(first.Items[^1].Id, first.NextBeforeId);
        var next = await store.ReadHistoryAsync(DeviceId, null, null, "ok", first.NextBeforeId, 2, default);
        Assert.Equal(new double?[] { 0, 13 }, next.Items.Select(x => x.CurrentRmsA));
        Assert.Null(next.NextBeforeId);

        var warnings = await store.WarningHistoryAsync(DeviceId, null, 1, default);
        Assert.Equal(14, Assert.Single(warnings.Items).OpenedCurrentA);
        var older = await store.WarningHistoryAsync(DeviceId, warnings.NextBeforeId, 1, default);
        Assert.Equal(13, Assert.Single(older.Items).OpenedCurrentA);
        Assert.Null(older.NextBeforeId);
    }

    [PostgresFact]
    public async Task InvalidPackets_LeaveStateAndHistoryIntact()
    {
        await using var db = CreateDataSource();
        var store = new ReadingStore(db);
        var telemetry = new DeviceTelemetry(clock, DeviceId, store, new DeviceLimits(db, DeviceId, 16));
        await telemetry.RestoreAsync(default);
        await SendCurrentAsync(telemetry, 13);
        var before = telemetry.Read(16);
        clock.Advance(1);

        byte[] Error(string code) => JsonSerializer.SerializeToUtf8Bytes(
            new { device_id = DeviceId, status = "error", error_code = code });
        var ok = JsonSerializer.SerializeToUtf8Bytes(new { device_id = DeviceId, status = "ok", current_rms_a = 0 });
        Assert.False(await telemetry.TryAcceptAsync(Topic + "/extra", ok, default));
        Assert.False(await telemetry.TryAcceptAsync(Topic, "{bad"u8.ToArray(), default));
        Assert.False(await telemetry.TryAcceptAsync(Topic, Error(" "), default));
        Assert.False(await telemetry.TryAcceptAsync(Topic, Error(new string('x', 65)), default));
        Assert.False(await telemetry.TryAcceptAsync(Topic, Error("bad\0code"), default));
        var oversized = ok.Concat(Enumerable.Repeat((byte)' ', 1025 - ok.Length)).ToArray();
        Assert.False(await telemetry.TryAcceptAsync(Topic, oversized, default));
        foreach (var packet in new object[]
        {
            new { device_id = "other", status = "ok", current_rms_a = 0 },
            new { device_id = DeviceId, status = "ok", current_rms_a = -1 },
            new { device_id = DeviceId, status = "ok" },
            new { device_id = DeviceId, status = "error", error_code = "failed", current_rms_a = 0 }
        })
            Assert.False(await telemetry.TryAcceptAsync(Topic, JsonSerializer.SerializeToUtf8Bytes(packet), default));
        Assert.Equal(before, telemetry.Read(16));
        Assert.Single((await store.ReadHistoryAsync(DeviceId, null, null, null, null, 10, default)).Items);
        Assert.True(await telemetry.TryAcceptAsync(Topic, Error(new string('x', 64)), default));
    }

    private async Task SendCurrentAsync(DeviceTelemetry telemetry, double current)
    {
        clock.Advance(1);
        var packet = JsonSerializer.SerializeToUtf8Bytes(new { device_id = DeviceId, status = "ok", current_rms_a = current });
        Assert.True(await telemetry.TryAcceptAsync(Topic, packet, default));
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }
}

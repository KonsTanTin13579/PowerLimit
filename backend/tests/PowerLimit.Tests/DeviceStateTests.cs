using PowerLimit.Api.Telemetry;

namespace PowerLimit.Tests;

public class DeviceStateTests
{
    private static readonly DateTimeOffset ReceivedAt = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData(0, 0, 16)]
    [InlineData(8.4, 52.5, 7.6)]
    [InlineData(16, 100, 0)]
    [InlineData(17, 106.25, -1)]
    public void LiveReading_CalculatesPercentAndSignedReserve(double current, double percent, double reserve)
    {
        var reading = new DeviceReading("ok", current, null, ReceivedAt);

        var state = DeviceState.Calculate("test", reading, 16, false, ReceivedAt);

        Assert.Equal("online", state.Connection);
        Assert.Equal(current, state.CurrentRmsA);
        Assert.Equal(percent, state.LoadPercent!.Value, 10);
        Assert.Equal(reserve, state.ReserveA!.Value, 10);
    }

    [Fact]
    public void LimitChange_RecalculatesSameSample()
    {
        var reading = new DeviceReading("ok", 8, null, ReceivedAt);

        var before = DeviceState.Calculate("test", reading, 16, false, ReceivedAt);
        var after = DeviceState.Calculate("test", reading, 10, false, ReceivedAt);

        Assert.Equal(50d, before.LoadPercent);
        Assert.Equal(8d, before.ReserveA);
        Assert.Equal(80d, after.LoadPercent);
        Assert.Equal(2d, after.ReserveA);
        Assert.Equal(before.ReceivedAt, after.ReceivedAt);
    }

    [Fact]
    public void BeforeFirstPacket_StateIsUnknown()
    {
        var state = DeviceState.Calculate("test", null, 16, false, ReceivedAt);

        Assert.Equal("unknown", state.Connection);
        Assert.Null(state.ReceivedAt);
        Assert.False(state.WarningActive);
        AssertNoMeasurement(state);
    }

    [Theory]
    [InlineData("adc_read_failed")]
    [InlineData("current_uncalibrated")]
    public void SensorError_KeepsConnectionAndWarningButHidesMeasurements(string code)
    {
        var error = new DeviceReading("error", null, code, ReceivedAt);

        var state = DeviceState.Calculate("test", error, 16, true, ReceivedAt);

        Assert.Equal("online", state.Connection);
        Assert.Equal(code, state.ErrorCode);
        Assert.True(state.WarningActive);
        AssertNoMeasurement(state);
    }

    [Fact]
    public void Offline_OnlyAfterTenSeconds_KeepsOpenWarning()
    {
        var reading = new DeviceReading("ok", 13, null, ReceivedAt);
        var deadline = ReceivedAt.AddSeconds(10);

        var fresh = DeviceState.Calculate("test", reading, 16, true, deadline);
        var offline = DeviceState.Calculate("test", reading, 16, true, deadline.AddTicks(1));

        Assert.Equal("online", fresh.Connection);
        Assert.Equal(13d, fresh.CurrentRmsA);
        Assert.Equal("offline", offline.Connection);
        Assert.Equal(ReceivedAt, offline.ReceivedAt);
        Assert.True(offline.WarningActive);
        AssertNoMeasurement(offline);
    }

    private static void AssertNoMeasurement(DeviceState state)
    {
        Assert.Null(state.CurrentRmsA);
        Assert.Null(state.LoadPercent);
        Assert.Null(state.ReserveA);
    }
}

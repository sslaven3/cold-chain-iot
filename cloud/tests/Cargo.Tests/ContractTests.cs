using System.Text.Json;
using Cargo.Data.Telemetry;

namespace Cargo.Tests;

/// <summary>The C# models must read the shared example payloads in contracts/examples.</summary>
public class ContractTests
{
    private static T Load<T>(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "contracts", "examples", name);
        var msg = JsonSerializer.Deserialize<T>(File.ReadAllText(path), TelemetryJson.Options);
        Assert.NotNull(msg);
        return msg;
    }

    [Fact]
    public void Telemetry_example_deserializes()
    {
        var msg = Load<TelemetryMessage>("telemetry.example.json");

        Assert.Equal(1, msg.V);
        Assert.Equal("TRK-07", msg.TruckId);
        Assert.Equal(18234, msg.Seq);
        Assert.True(msg.Buffered);
        Assert.Equal(2, msg.CargoTempC.Length);
        Assert.Equal(39.6295, msg.Gps.Lat);
        Assert.True(msg.SentTime > msg.EventTime);
    }

    [Fact]
    public void Event_example_deserializes()
    {
        var msg = Load<DeviceEventMessage>("event.example.json");
        Assert.Equal("door_open", msg.Type);
    }

    [Fact]
    public void Status_example_deserializes()
    {
        var msg = Load<StatusMessage>("status.example.json");
        Assert.Equal("offline", msg.State);
    }
}

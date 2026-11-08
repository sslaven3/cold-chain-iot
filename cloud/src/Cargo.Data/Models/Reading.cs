
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cargo.Data.Models;

public sealed class Reading
{
    public string? ShipmentId { get; set; }
    public string? LinkedBy { get; set; }
    public string TruckId { get; set; } = string.Empty;
    public string BootId { get; set; } = string.Empty;
    public long Seq { get; set; }
    public DateTime EventTime { get; set; }
    public DateTime SentTime { get; set; }
    public DateTime ReceivedAt { get; set; }
    public bool Buffered { get; set; }
    public float?[] CargoTempC { get; set; } = [];

    [JsonIgnore]
    public string? CargoTempCJson
    {
        get => JsonSerializer.Serialize(CargoTempC);
        set => CargoTempC = value is null
            ? []
            : JsonSerializer.Deserialize<float?[]>(value) ?? [];
    }
    public float? AmbientTempC { get; set; }
    public float? HumidityPct { get; set; }
    public float? LightLux { get; set; }
    public float? ShockG { get; set; }
    public bool DoorOpen { get; set; }
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    public float? SpeedKph { get; set; }
    public float? Heading { get; set; }
    public float? BatteryPct { get; set; }
    public float? RssiDbm { get; set; }
    public int? BufferDepth { get; set; }
}

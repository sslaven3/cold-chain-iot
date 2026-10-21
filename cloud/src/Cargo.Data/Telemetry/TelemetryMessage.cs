using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cargo.Data.Telemetry;

/// <summary>
/// Payload on wvicba/v1/trucks/{truck_id}/telemetry.
/// Mirrors contracts/telemetry.schema.json; keep the two in sync.
/// </summary>
public sealed record TelemetryMessage(
    int V,
    string TruckId,
    string BootId,
    long Seq,
    DateTimeOffset EventTime,
    DateTimeOffset SentTime,
    bool Buffered,
    string? ShipmentId,
    double?[] CargoTempC,
    double? AmbientTempC,
    double? HumidityPct,
    double? LightLux,
    double? ShockG,
    bool DoorOpen,
    GpsFix Gps,
    double BatteryPct,
    double? RssiDbm,
    int BufferDepth);

public sealed record GpsFix(double Lat, double Lon, double SpeedKph, double Heading);

/// <summary>Payload on wvicba/v1/trucks/{truck_id}/events (contracts/event.schema.json).</summary>
public sealed record DeviceEventMessage(
    int V,
    string TruckId,
    string BootId,
    long Seq,
    DateTimeOffset EventTime,
    DateTimeOffset SentTime,
    bool Buffered,
    string? ShipmentId,
    string Type,
    double? Value,
    string? Detail);

/// <summary>Retained payload on wvicba/v1/trucks/{truck_id}/status (contracts/status.schema.json).</summary>
public sealed record StatusMessage(
    int V,
    string TruckId,
    string State,
    string? BootId,
    DateTimeOffset? At);

public static class TelemetryJson
{
    /// <summary>The wire format is snake_case JSON.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

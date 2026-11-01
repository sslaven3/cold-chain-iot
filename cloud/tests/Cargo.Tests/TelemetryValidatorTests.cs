using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cargo.Ingest;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cargo.Tests;

public sealed class TelemetryValidatorTests
{
    private static readonly Lazy<TelemetryValidator> validator = new(() => new TelemetryValidator(NullLogger<TelemetryValidator>.Instance));

    [Fact]
    public void Valid_telemetry_passes_validation()
    {
        // Arrange
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "contracts",
            "examples",
            "telemetry.example.json");

        byte[] payload = File.ReadAllBytes(path);

        // Act
        bool result = validator.Value.Validate(payload);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void Invalid_battery_percentage_fails_validation()
    {
        // Arrange
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "contracts",
            "examples",
            "telemetry.example.json");

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;

        json["battery_pct"] = 150;

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(json);

        // Act
        bool result = validator.Value.Validate(payload);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void Malformed_Json_fails_validation()
    {
        string malformedJson = @"
            {
                ""Name"": ""Espresso Machine"",
                // Local price
                Price: 89.99,
            }";

        byte[] payload = Encoding.UTF8.GetBytes(malformedJson);

        // Act
        bool result = validator.Value.Validate(payload);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void Missing_required_property_fails_validation()
    {
        // Arrange
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "contracts",
            "examples",
            "telemetry.example.json");

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;

        JsonObject jsonObject = json.AsObject();
        bool wasRemoved = jsonObject.Remove("battery_pct");

        Assert.True(wasRemoved);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(json);

        // Act
        bool result = validator.Value.Validate(payload);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void Event_time_improperly_formatted_fails_validation()
    {
        // Arrange
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "contracts",
            "examples",
            "telemetry.example.json");

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;

        json["event_time"] = "crack of dawn";

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(json);

        bool result = validator.Value.Validate(payload);

        Assert.False(result);
    }

    [Fact]
    public void Sent_time_improperly_formatted_fails_validation()
    {
        // Arrange
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "contracts",
            "examples",
            "telemetry.example.json");

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;

        json["sent_time"] = "right meow";

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(json);

        bool result = validator.Value.Validate(payload);

        Assert.False(result);
    }
}

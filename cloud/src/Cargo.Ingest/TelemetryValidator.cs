using System.Text.Json;
using Json.Schema;

namespace Cargo.Ingest;

/// <summary>Validates a payload against one of the JSON Schemas in contracts/.</summary>
public abstract class ContractValidator
{
    private readonly ILogger logger;
    private readonly JsonSchema schema;
    private readonly string schemaFile;

    protected ContractValidator(ILogger logger, string schemaFile)
    {
        this.logger = logger;
        this.schemaFile = schemaFile;
        string schemaPath = Path.Combine(AppContext.BaseDirectory, "contracts", schemaFile);
        string schemaText = File.ReadAllText(schemaPath);
        this.schema = JsonSchema.FromText(schemaText);
    }

    public bool Validate(byte[] message)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(message);

            EvaluationResults results = schema.Evaluate(doc.RootElement, new EvaluationOptions
            {
                RequireFormatValidation = true
            });

            return results.IsValid;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Malformed JSON received for {Schema}.", schemaFile);
            return false;
        }
    }
}

/// <summary>wvicba/v1/trucks/{truck_id}/telemetry against contracts/telemetry.schema.json.</summary>
public sealed class TelemetryValidator(ILogger<TelemetryValidator> logger)
    : ContractValidator(logger, "telemetry.schema.json");

/// <summary>wvicba/v1/trucks/{truck_id}/events against contracts/event.schema.json.</summary>
public sealed class DeviceEventValidator(ILogger<DeviceEventValidator> logger)
    : ContractValidator(logger, "event.schema.json");

/// <summary>wvicba/v1/trucks/{truck_id}/status against contracts/status.schema.json.</summary>
public sealed class StatusValidator(ILogger<StatusValidator> logger)
    : ContractValidator(logger, "status.schema.json");

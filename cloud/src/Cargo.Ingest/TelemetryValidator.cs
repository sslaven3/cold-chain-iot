using System.Text.Json;
using Json.Schema;

namespace Cargo.Ingest;

public sealed class TelemetryValidator
{
    private readonly ILogger<TelemetryValidator> logger;
    private readonly JsonSchema schema;

    public TelemetryValidator(ILogger<TelemetryValidator> logger)
    {
        this.logger = logger;
        string schemaPath = Path.Combine(AppContext.BaseDirectory, "contracts", "telemetry.schema.json");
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
            logger.LogWarning(ex, "Malformed telemetry JSON received.");
            return false;
        }
    }
}

using Cargo.Data;
using Cargo.Ingest;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddFilter("Npgsql.Command", LogLevel.Warning);

builder.Services.AddCargoData(builder.Configuration);
builder.Services.Configure<MqttOptions>(builder.Configuration.GetSection(MqttOptions.Section));
builder.Services.Configure<IngestOptions>(builder.Configuration.GetSection(IngestOptions.Section));
builder.Services.AddSingleton<TelemetryValidator>();
builder.Services.AddSingleton<DeviceEventValidator>();
builder.Services.AddSingleton<StatusValidator>();
builder.Services.AddHostedService<IngestWorker>();

builder.Build().Run();

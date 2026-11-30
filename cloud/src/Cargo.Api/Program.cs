using Cargo.Api.Endpoints;
using Cargo.Api.Health;
using Cargo.Api.Hubs;
using Cargo.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCargoData(builder.Configuration);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o => o.SwaggerDoc("v1", new() { Title = "Cold-Chain Shipment Monitor API", Version = "v1" }));
builder.Services.AddSignalR();
// Postgres NOTIFY (V009) -> SignalR /hubs/live.
builder.Services.AddHostedService<LiveRelay>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgres");

var app = builder.Build();

// Swagger stays on in every environment: it is part of the demo.
app.UseSwagger();
app.UseSwaggerUI();

app.MapHealthChecks("/api/health");

var api = app.MapGroup("/api");
api.MapTruckEndpoints();
api.MapReadingEndpoints();
api.MapShipmentEndpoints();
api.MapAlertEndpoints();

app.MapHub<LiveHub>("/hubs/live");

app.Run();

// Lets WebApplicationFactory find the entry point in integration tests.
public partial class Program;

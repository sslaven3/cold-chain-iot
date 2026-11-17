using Cargo.Data;
using Cargo.Processor;
using Npgsql;

var builder = Host.CreateApplicationBuilder(args);

//////////
var environment = builder.Environment.EnvironmentName;
var connectionString = builder.Configuration.GetConnectionString("Postgres");

Console.WriteLine($"Environment: {environment}");
Console.WriteLine($"Postgres configured: {!string.IsNullOrWhiteSpace(connectionString)}");

if (!string.IsNullOrWhiteSpace(connectionString))
{
    var csb = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);

    Console.WriteLine($"Host: {csb.Host}");
    Console.WriteLine($"Port: {csb.Port}");
    Console.WriteLine($"Database: {csb.Database}");
    Console.WriteLine($"Username: {csb.Username}");
    Console.WriteLine($"Password configured: {!string.IsNullOrEmpty(csb.Password)}");
}
///////////

builder.Services.AddCargoData(builder.Configuration);
builder.Services.AddHostedService<ProcessorWorker>();

builder.Build().Run();

using Cargo.Data;
using Cargo.Processor;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddCargoData(builder.Configuration);
builder.Services.AddHostedService<ProcessorWorker>();

builder.Build().Run();

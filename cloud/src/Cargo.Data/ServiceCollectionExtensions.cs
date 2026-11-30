using Cargo.Data.Repositories;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Cargo.Data;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers a pooled NpgsqlDataSource from ConnectionStrings:Postgres and the
    /// Dapper repositories. Every cloud service calls this once at startup.
    /// </summary>
    public static IServiceCollection AddCargoData(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");

        // snake_case columns -> PascalCase records
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        services.AddNpgsqlDataSource(connectionString);
        services.AddSingleton<TruckRepository>();
        services.AddSingleton<ReadingRepository>();
        services.AddSingleton<DeviceEventRepository>();
        services.AddSingleton<ConnectivitySessionRepository>();
        services.AddScoped<ShipmentRepository>();
        services.AddSingleton<ExcursionRepository>();
        services.AddSingleton<AlertRepository>();
        services.AddSingleton<CoverageGapRepository>();
        return services;
    }
}

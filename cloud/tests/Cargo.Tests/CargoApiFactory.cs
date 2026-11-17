using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cargo.Tests;

/// <summary>
/// Starts the API with the given Postgres connection string. UseSetting is applied
/// before Program.cs reads configuration; ConfigureAppConfiguration is applied too late
/// for AddCargoData to see it.
/// </summary>
public sealed class CargoApiFactory(string connectionString) : WebApplicationFactory<Program>
{
    /// <summary>Valid syntax but never opened: for tests that stop at input validation.</summary>
    public const string NoDatabase = "Host=localhost;Database=unused";

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:Postgres", connectionString);
}

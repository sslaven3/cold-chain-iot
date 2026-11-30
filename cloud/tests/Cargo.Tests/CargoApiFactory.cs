using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cargo.Tests;

/// <summary>
/// Starts the API with the given Postgres connection string. UseSetting is applied
/// before Program.cs reads configuration; ConfigureAppConfiguration is applied too late
/// for AddCargoData to see it.
/// </summary>
public sealed class CargoApiFactory(string connectionString, string? writeKey = CargoApiFactory.WriteKey)
    : WebApplicationFactory<Program>
{
    /// <summary>Valid syntax but never opened: for tests that stop at input validation.</summary>
    public const string NoDatabase = "Host=localhost;Database=unused";

    /// <summary>The API write key the factory configures unless a test passes another.</summary>
    public const string WriteKey = "test-write-key";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", connectionString);
        builder.UseSetting("Api:WriteKey", writeKey ?? "");
    }

    /// <summary>A client that sends the write key, for the POST endpoints.</summary>
    public HttpClient CreateWriterClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WriteKey);
        return client;
    }
}

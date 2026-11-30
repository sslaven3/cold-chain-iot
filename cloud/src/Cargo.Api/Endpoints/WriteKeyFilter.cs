using System.Security.Cryptography;
using System.Text;

namespace Cargo.Api.Endpoints;

/// <summary>
/// Guards the API's write endpoints. Caddy exposes /api/* publicly, so a POST must carry
/// the X-Api-Key header matching Api:WriteKey (env Api__WriteKey, from API_WRITE_KEY in
/// .env). With no key configured, writes are off and return 403. GET endpoints stay open.
/// </summary>
public static class WriteKeyFilter
{
    public const string Header = "X-Api-Key";

    public static TBuilder RequireWriteKey<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var expected = http.RequestServices
                .GetRequiredService<IConfiguration>()["Api:WriteKey"];

            if (string.IsNullOrWhiteSpace(expected))
            {
                return Results.Problem(
                    "Writes are turned off: no API write key is configured (API_WRITE_KEY).",
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var given = http.Request.Headers[Header].ToString();

            if (!Matches(given, expected))
            {
                return Results.Problem(
                    $"Send the API write key in the {Header} header.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            return await next(context);
        });

        return builder;
    }

    /// <summary>Constant-time comparison, so response timing doesn't leak the key.</summary>
    private static bool Matches(string given, string expected) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(given)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}

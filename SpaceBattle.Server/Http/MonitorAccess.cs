using System.Security.Cryptography;
using System.Text;

namespace SpaceBattle.Server;

internal sealed class PlayerAction;

public static class MonitorAccess
{
    public static void MapMonitorAccess(this WebApplication app)
    {
        var player = ReadCode(app.Configuration, "Player");
        var admin = ReadCode(app.Configuration, "Admin");
        if (CryptographicOperations.FixedTimeEquals(player, admin))
            throw new InvalidOperationException("Player and admin codes must differ.");

        string Role(HttpContext context)
        {
            var code = context.Request.Headers["X-Game-Code"].ToString();
            if (code.Length == 0) return "observer";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(code));
            if (CryptographicOperations.FixedTimeEquals(hash, admin)) return "admin";
            return CryptographicOperations.FixedTimeEquals(hash, player) ? "player" : "observer";
        }

        app.MapGet("/monitor/role", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { role = Role(context) });
        });
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (HttpMethods.IsPost(request.Method) && !request.Path.StartsWithSegments("/internal"))
            {
                var role = Role(context);
                var playerAction = context.GetEndpoint()?.Metadata.GetMetadata<PlayerAction>() is not null;
                if (role != "admin" && !(role == "player" && playerAction))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { reason = "Недостаточно прав для этого действия" });
                    return;
                }
            }
            await next();
        });
    }

    private static byte[] ReadCode(IConfiguration configuration, string role)
    {
        var code = configuration[$"Access:{role}Code"];
        if (string.IsNullOrWhiteSpace(code))
        {
            code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            Console.WriteLine($"{role} code: {code}");
        }
        if (code.Length is < 16 or > 256 || code.Any(c => c < 33 || c > 126))
            throw new ArgumentException($"Access:{role}Code requires 16 to 256 printable ASCII characters without spaces.");
        return SHA256.HashData(Encoding.UTF8.GetBytes(code));
    }
}

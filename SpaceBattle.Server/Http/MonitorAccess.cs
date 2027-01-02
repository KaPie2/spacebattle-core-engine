using System.Security.Cryptography;
using System.Text;
using SpaceBattle.Lib;

namespace SpaceBattle.Server;

internal sealed class PlayerAction;

public static class MonitorAccess
{
    public static void MapMonitorAccess(this WebApplication app)
    {
        var player = ReadCode(app.Configuration, "Player");
        var admin = ReadCode(app.Configuration, "Admin");
        Guard.Reject(CryptographicOperations.FixedTimeEquals(player, admin),
            () => new InvalidOperationException("Player and admin codes must differ."));

        string Role(HttpContext context)
        {
            var code = context.Request.Headers["X-Game-Code"].ToString();
            return code.Length == 0
                ? "observer"
                : MatchRole(SHA256.HashData(Encoding.UTF8.GetBytes(code)), admin, player);
        }

        app.MapGet("/monitor/role", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { role = Role(context) });
        });
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var protectedPost = HttpMethods.IsPost(request.Method) && !request.Path.StartsWithSegments("/internal");
            var role = protectedPost ? Role(context) : string.Empty;
            var playerAction = context.GetEndpoint()?.Metadata.GetMetadata<PlayerAction>() is not null;
            var denied = protectedPost && role != "admin" && !(role == "player" && playerAction);
            await (denied ? RejectForbiddenAsync(context) : next());
        });
    }

    private static string MatchRole(byte[] hash, byte[] admin, byte[] player) =>
        CryptographicOperations.FixedTimeEquals(hash, admin)
            ? "admin"
            : CryptographicOperations.FixedTimeEquals(hash, player) ? "player" : "observer";

    private static Task RejectForbiddenAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return context.Response.WriteAsJsonAsync(new { reason = "Недостаточно прав для этого действия" });
    }

    private static byte[] ReadCode(IConfiguration configuration, string role)
    {
        var configured = configuration[$"Access:{role}Code"];
        var missing = string.IsNullOrWhiteSpace(configured);
        var code = missing ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) : configured!;
        Guard.When(missing, () => Console.WriteLine($"{role} code: {code}"));
        Guard.Reject(code.Length is < 16 or > 256 || code.Any(c => c < 33 || c > 126),
            () => new ArgumentException($"Access:{role}Code requires 16 to 256 printable ASCII characters without spaces."));
        return SHA256.HashData(Encoding.UTF8.GetBytes(code));
    }
}

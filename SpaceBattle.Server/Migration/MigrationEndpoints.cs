using System.Security.Cryptography;
using System.Text;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed record TransferRequest(string GameId, string TargetServerId);

public static class MigrationEndpoints
{
    public static void Map(WebApplication app, MigrationOptions settings, ServerMigrationService service)
    {
        var routes = app.MapGroup("/internal/transfers");
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(settings.SharedKey));
        routes.AddEndpointFilter(async (context, next) =>
        {
            var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(context.HttpContext.Request.Headers["X-Migration-Key"].ToString()));
            if (!CryptographicOperations.FixedTimeEquals(key, supplied)) return Results.Unauthorized();
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException) { return Results.BadRequest(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
            catch (OperationCanceledException) { return Results.StatusCode(504); }
        });
        routes.MapPost("", (GameMigrationPackage package) => Results.Json(service.Accept(package)));
        routes.MapPost("/start", async (TransferRequest request) => Results.Json(await service.TransferAsync(request.GameId, request.TargetServerId)));
        routes.MapGet("/{operationId}", (string operationId) => Results.Json(service.Status(operationId)));
        routes.MapGet("", () => Results.Json(service.PendingExports()));
        routes.MapPost("/{operationId}/resolve", (string operationId) => Results.Json(service.Resolve(operationId)));
        routes.MapPost("/{operationId}/reconcile", async (string operationId) => Results.Json(await service.ReconcileAsync(operationId)));
        routes.MapPost("/commands", (RemoteCommandEnvelope request) => Results.Json(service.SubmitForwarded(request)));
    }
}

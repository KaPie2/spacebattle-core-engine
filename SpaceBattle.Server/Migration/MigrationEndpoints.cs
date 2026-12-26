using System.Security.Cryptography;
using System.Text;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed record TransferRequest(string GameId, string TargetServerId);

public static class MigrationEndpoints
{
    public static void Map(WebApplication app, MigrationOptions settings, ServerMigrationService service)
    {
        var transfers = app.MapGroup("");
        transfers.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException) { return Results.BadRequest(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
            catch (OperationCanceledException) { return Results.StatusCode(504); }
        });
        async Task<IResult> Start(TransferRequest request) =>
            Results.Json(await service.TransferAsync(request.GameId, request.TargetServerId));

        if (settings.LocalMonitor)
        {
            var laptops = !string.IsNullOrEmpty(settings.PeerFingerprint);
            var peers = settings.Peers.Where(p => laptops || new Uri(p.Value).IsLoopback)
                .ToDictionary(p => p.Key, p => laptops ? "" : p.Value);
            transfers.MapGet("/monitor/peers", () => Results.Ok(peers));
            transfers.MapPost("/monitor/transfer", async Task<IResult> (HttpContext context, TransferRequest request) =>
            {
                var http = context.Request;
                var remote = context.Connection.RemoteIpAddress;
                if (remote is null || !System.Net.IPAddress.IsLoopback(remote) ||
                    http.Host.Host != "127.0.0.1" || http.Headers.Origin.ToString() != $"{http.Scheme}://{http.Host}" ||
                    string.IsNullOrEmpty(request.TargetServerId) || !peers.ContainsKey(request.TargetServerId))
                    return Results.StatusCode(403);
                return await Start(request);
            });
        }

        var routes = transfers.MapGroup("/internal/transfers");
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(settings.SharedKey));
        routes.AddEndpointFilter(async (context, next) =>
        {
            var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(context.HttpContext.Request.Headers["X-Migration-Key"].ToString()));
            return CryptographicOperations.FixedTimeEquals(key, supplied) ? await next(context) : Results.Unauthorized();
        });
        routes.MapPost("", (GameMigrationPackage package) => Results.Json(service.Accept(package)));
        routes.MapPost("/start", Start);
        routes.MapGet("/{operationId}", (string operationId) => Results.Json(service.Status(operationId)));
        routes.MapGet("", () => Results.Json(service.PendingExports()));
        routes.MapPost("/{operationId}/resolve", (string operationId) => Results.Json(service.Resolve(operationId)));
        routes.MapPost("/{operationId}/reconcile", async (string operationId) => Results.Json(await service.ReconcileAsync(operationId)));
        routes.MapPost("/commands", (RemoteCommandEnvelope request) => Results.Json(service.SubmitForwarded(request)));
    }
}

using System.Security.Cryptography;
using System.Text;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed record TransferRequest(string GameId, string TargetServerId);

public static class MigrationEndpoints
{
    public static RouteGroupBuilder Map(WebApplication app, MigrationOptions settings, ServerMigrationService service)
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

        Guard.When(settings.LocalMonitor, () => MapLocalMonitor(app, transfers, settings, service));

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
        var play = routes.MapGroup("/play");
        play.MapPost("/execute", (ProxySubmission request) => service.ReceiveProxy(request));
        return play;
    }

    private static void MapLocalMonitor(
        WebApplication app,
        RouteGroupBuilder transfers,
        MigrationOptions settings,
        ServerMigrationService service)
    {
        var laptops = !string.IsNullOrEmpty(settings.PeerFingerprint);
        var peers = settings.Peers.Where(p => laptops || new Uri(p.Value).IsLoopback)
            .ToDictionary(p => p.Key, p => laptops ? "" : p.Value);
        transfers.MapGet("/monitor/peers", () => Results.Ok(peers));
        transfers.MapGet("/monitor/pending", () => Results.Ok(service.PendingExports()));
        var monitor = transfers.MapGroup("/monitor");
        monitor.AddEndpointFilter(async (call, next) =>
        {
            var context = call.HttpContext;
            var http = context.Request;
            var remote = context.Connection.RemoteIpAddress;
            var allowed = remote is not null && System.Net.IPAddress.IsLoopback(remote) &&
                http.Host.Host == "127.0.0.1" && http.Headers.Origin.ToString() == $"{http.Scheme}://{http.Host}";
            return !allowed
                ? Results.StatusCode(403)
                : await ExecuteMonitorCallAsync(app.Logger, call, next);
        });
        monitor.MapPost("/transfer", async Task<IResult> (TransferRequest request) =>
        {
            return string.IsNullOrEmpty(request.TargetServerId) || !peers.ContainsKey(request.TargetServerId)
                ? Results.BadRequest()
                : Results.Json(await service.TransferFromMonitorAsync(request.GameId, request.TargetServerId));
        });
        monitor.MapPost("/resolve/{operationId}", async (string operationId) =>
            Results.Json(await service.ResolveFromMonitorAsync(operationId)));
    }

    private static async ValueTask<object?> ExecuteMonitorCallAsync(
        ILogger logger,
        EndpointFilterInvocationContext call,
        EndpointFilterDelegate next)
    {
        try { return await next(call); }
        catch (IOException error) when (error.InnerException is HttpRequestException failure)
        {
            logger.LogWarning(error, "Monitor transfer failed");
            var reason = failure.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? "Сервер отклонил ключ подключения"
                : failure.HttpRequestError == HttpRequestError.SecureConnectionError
                    ? "Ошибка HTTPS. Проверьте код подключения и время на ноутбуках"
                    : "Нет связи со вторым сервером. Проверьте Wi-Fi и порт 5443";
            return Results.Text(reason, statusCode: 502);
        }
    }
}

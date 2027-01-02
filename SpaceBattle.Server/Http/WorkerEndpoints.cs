using System.Security.Cryptography;
using System.Text;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed record WorkerTransferRequest(string TargetWorkerId);

internal sealed class WorkerEndpoints
{
    private static readonly IReadOnlyDictionary<TransferResult, int> StatusByTransfer =
        new Dictionary<TransferResult, int>
        {
            [TransferResult.Transferred] = StatusCodes.Status200OK,
            [TransferResult.AlreadyAssigned] = StatusCodes.Status200OK,
            [TransferResult.UnknownGame] = StatusCodes.Status404NotFound,
            [TransferResult.UnknownWorker] = StatusCodes.Status404NotFound,
            [TransferResult.InProgress] = StatusCodes.Status409Conflict,
            [TransferResult.TargetFull] = StatusCodes.Status429TooManyRequests
        };

    private readonly byte[] _expected;

    internal WorkerEndpoints(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
            throw new ArgumentException("WorkerControl:Key requires at least 32 characters.");
        _expected = SHA256.HashData(Encoding.UTF8.GetBytes(key));
    }

    internal void Map(WebApplication app, IWorkerTransfers transfers)
    {
        var group = app.MapGroup("/internal");
        group.AddEndpointFilter(async (context, next) =>
        {
            var provided = context.HttpContext.Request.Headers["X-Worker-Key"].ToString();
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
            if (!CryptographicOperations.FixedTimeEquals(_expected, hash)) return Results.Unauthorized();
            return await next(context);
        });
        group.MapGet("/workers", () => Results.Ok(transfers.Workers()));
        group.MapPost("/games/{gameId}/transfer-worker", async (string gameId, WorkerTransferRequest request,
            CancellationToken aborted) =>
        {
            if (string.IsNullOrWhiteSpace(request.TargetWorkerId)) return Results.BadRequest();
            var result = await transfers.TransferAsync(gameId, request.TargetWorkerId).WaitAsync(aborted);
            var status = StatusByTransfer.GetValueOrDefault(result, StatusCodes.Status503ServiceUnavailable);
            return Results.Json(new { gameId, request.TargetWorkerId, status = result.ToString() }, statusCode: status);
        });
    }
}

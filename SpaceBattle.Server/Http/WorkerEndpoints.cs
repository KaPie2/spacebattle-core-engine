using System.Security.Cryptography;
using System.Text;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed record WorkerTransferRequest(string TargetWorkerId);

internal sealed class WorkerEndpoints
{
    private readonly byte[] _expected;

    internal WorkerEndpoints(string key)
    {
        Guard.Reject(string.IsNullOrWhiteSpace(key) || key.Length < 32,
            () => new ArgumentException("WorkerControl:Key requires at least 32 characters."));
        _expected = SHA256.HashData(Encoding.UTF8.GetBytes(key));
    }

    internal void Map(WebApplication app, IWorkerTransfers transfers)
    {
        var group = app.MapGroup("/internal");
        group.AddEndpointFilter(async (context, next) =>
        {
            var provided = context.HttpContext.Request.Headers["X-Worker-Key"].ToString();
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
            return CryptographicOperations.FixedTimeEquals(_expected, hash)
                ? await next(context)
                : Results.Unauthorized();
        });
        group.MapGet("/workers", () => Results.Ok(transfers.Workers()));
        group.MapPost("/games/{gameId}/transfer-worker", async Task<IResult> (string gameId, WorkerTransferRequest request,
            CancellationToken aborted) =>
        {
            return string.IsNullOrWhiteSpace(request.TargetWorkerId)
                ? Results.BadRequest()
                : await TransferAndBuildResultAsync(transfers, gameId, request.TargetWorkerId, aborted);
        });
    }

    private static async Task<IResult> TransferAndBuildResultAsync(
        IWorkerTransfers transfers, string gameId, string targetWorkerId, CancellationToken aborted)
    {
        var result = await transfers.TransferAsync(gameId, targetWorkerId).WaitAsync(aborted);
        var status = result switch
        {
            TransferResult.Transferred or TransferResult.AlreadyAssigned => 200,
            TransferResult.UnknownGame or TransferResult.UnknownWorker => 404,
            TransferResult.InProgress => 409,
            TransferResult.TargetFull => 429,
            _ => 503
        };
        return Results.Json(new { gameId, targetWorkerId, status = result.ToString() }, statusCode: status);
    }
}

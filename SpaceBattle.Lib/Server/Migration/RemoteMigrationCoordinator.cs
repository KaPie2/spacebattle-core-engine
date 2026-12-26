using System.Collections.Concurrent;
using System.Text.Json;

namespace SpaceBattle.Lib.Server;

public sealed class RemoteMigrationCoordinator(IMigrationSourceGameHost source, IRemoteMigrationTransport transport,
    Action<MigrationResult, Exception>? reportFailure = null)
{
    private sealed class Operation(GameMigrationPackage package)
    {
        public MigrationResult Result = MigrationResult.FromAck(package, null);
        public GameMigrationPackage? PendingPackage = package;
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    private readonly ConcurrentDictionary<string, Operation> _operations = new();

    public async Task<MigrationResult> TransferAsync(string gameId, string target, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        var package = await source.PrepareExportAsync(gameId, target, id, token);
        var operation = new Operation(package);
        await operation.Gate.WaitAsync();
        _operations[id] = operation;
        try
        {
            var ack = await transport.SendMigrationAsync(package, token);
            return Apply(operation, MigrationResult.FromAck(package, ack));
        }
        catch (Exception error) when (IsUncertain(error))
        {
            reportFailure?.Invoke(operation.Result, error);
            return operation.Result;
        }
        finally { operation.Gate.Release(); }
    }

    public Task<MigrationResult> ReconcileAsync(string id, CancellationToken token) =>
        ReconcileAsync(id, token, transport.QueryStatusAsync);

    public async Task<MigrationResult> ReconcileAsync(string id, CancellationToken token,
        Func<string, string, CancellationToken, Task<RemoteOperationLookupStatus>> lookup, bool retryMissing = false)
    {
        var operation = _operations[id];
        await operation.Gate.WaitAsync(token);
        try
        {
            var result = operation.Result;
            if (result.Status != MigrationStatus.Indeterminate) return result;
            var status = await lookup(result.TargetServerId, id, token);
            // Only resend the original immutable export, never start a second operation.
            if (retryMissing && status == RemoteOperationLookupStatus.NotFound && operation.PendingPackage is { } package)
            {
                var ack = await transport.SendMigrationAsync(package, token);
                return Apply(operation, MigrationResult.FromAck(package, ack));
            }
            return Apply(operation, result.Reconcile(status));
        }
        catch (Exception error) when (IsUncertain(error))
        {
            reportFailure?.Invoke(operation.Result, error);
            return operation.Result;
        }
        finally { operation.Gate.Release(); }
    }

    private static bool IsUncertain(Exception error) =>
        error is OperationCanceledException or TimeoutException or IOException or HttpRequestException or JsonException;

    private MigrationResult Apply(Operation operation, MigrationResult result)
    {
        if (result.Status == MigrationStatus.Completed)
            source.FinalizeExportWithProxy(result.GameId, result.TargetServerId, result.OperationId);
        else if (result.Status == MigrationStatus.Rejected)
            source.ResumeExportedGame(result.GameId, result.OperationId);
        if (result.Status != MigrationStatus.Indeterminate) operation.PendingPackage = null;
        return operation.Result = result;
    }
}

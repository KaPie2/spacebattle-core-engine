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

    private static readonly IReadOnlyDictionary<MigrationStatus, Action<IMigrationSourceGameHost, Operation, MigrationResult>> ApplyHandlers =
        new Dictionary<MigrationStatus, Action<IMigrationSourceGameHost, Operation, MigrationResult>>
        {
            [MigrationStatus.Completed] = (host, op, res) =>
            {
                host.FinalizeExportWithProxy(res.GameId, res.TargetServerId, res.OperationId);
                op.PendingPackage = null;
            },
            [MigrationStatus.Rejected] = (host, op, res) =>
            {
                host.ResumeExportedGame(res.GameId, res.OperationId);
                op.PendingPackage = null;
            },
            [MigrationStatus.Indeterminate] = (_, _, _) => { }
        };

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
            return result.Status != MigrationStatus.Indeterminate
                ? result
                : await ResolveIndeterminateAsync(operation, id, token, lookup, retryMissing);
        }
        catch (Exception error) when (IsUncertain(error))
        {
            reportFailure?.Invoke(operation.Result, error);
            return operation.Result;
        }
        finally { operation.Gate.Release(); }
    }

    private async Task<MigrationResult> ResolveIndeterminateAsync(
        Operation operation,
        string id,
        CancellationToken token,
        Func<string, string, CancellationToken, Task<RemoteOperationLookupStatus>> lookup,
        bool retryMissing)
    {
        var result = operation.Result;
        var status = await lookup(result.TargetServerId, id, token);
        // Only resend the original immutable export, never start a second operation.
        var canRetry = retryMissing && status == RemoteOperationLookupStatus.NotFound && operation.PendingPackage is not null;
        return canRetry
            ? Apply(operation, MigrationResult.FromAck(operation.PendingPackage!, await transport.SendMigrationAsync(operation.PendingPackage!, token)))
            : Apply(operation, result.Reconcile(status));
    }

    private static bool IsUncertain(Exception error) =>
        error is OperationCanceledException or TimeoutException or IOException or HttpRequestException or JsonException;

    private MigrationResult Apply(Operation operation, MigrationResult result)
    {
        ApplyHandlers[result.Status](source, operation, result);
        return operation.Result = result;
    }
}

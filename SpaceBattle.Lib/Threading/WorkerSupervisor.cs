namespace SpaceBattle.Lib;

public interface ISupervisedWorker : IWorkerInbox
{
    string WorkerId { get; }
    bool IsAlive { get; }
    bool IsFaulted { get; }
    IReadOnlyList<string> AssignedGames { get; }
    IReadOnlyList<GameCommandMessage> DrainPendingCommands();
    void Start();
    void StopAndRevokeOwnership();
}

public interface ISupervisedWorkerFactory
{
    ISupervisedWorker CreateReplacement(
        string workerId,
        IReadOnlyList<string> assignedGames,
        IReadOnlyList<GameCommandMessage> pendingCommands);
}

/// <summary>Наблюдает за рабочими потоками и заменяет только фатально завершившиеся воркеры без двойного владения.</summary>
public sealed class WorkerSupervisor
{
    private readonly object _gate = new();
    private readonly GameCommandRouter _router;
    private readonly ISupervisedWorkerFactory _factory;
    private readonly Dictionary<string, ISupervisedWorker> _workers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<GameCommandMessage>> _recoveryPending = new(StringComparer.Ordinal);

    public WorkerSupervisor(
        GameCommandRouter router,
        ISupervisedWorkerFactory factory)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public void RegisterWorker(ISupervisedWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);

        lock (_gate)
        {
            if (_workers.ContainsKey(worker.WorkerId))
            {
                throw new ArgumentException($"Воркер '{worker.WorkerId}' уже зарегистрирован.", nameof(worker));
            }

            _workers.Add(worker.WorkerId, worker);
            foreach (var gameId in worker.AssignedGames)
            {
                _router.RegisterIfAbsent(gameId, worker);
            }
        }
    }

    public ISupervisedWorker GetWorker(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        lock (_gate)
        {
            return _workers[workerId];
        }
    }

    public bool TryRecoverFaultedWorker(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        lock (_gate)
        {
            if (!_workers.TryGetValue(workerId, out var current))
            {
                return false;
            }

            // Живой (даже медленный/зависший) или штатно остановленный воркер не заменяется вторым владельцем.
            if (current.IsAlive || !current.IsFaulted)
            {
                return false;
            }

            current.StopAndRevokeOwnership();

            if (!_recoveryPending.TryGetValue(workerId, out var restoreQueue))
            {
                restoreQueue = current.DrainPendingCommands();
                _recoveryPending.Add(workerId, restoreQueue);
            }

            var assigned = current.AssignedGames;
            if (restoreQueue.Any(message => !assigned.Contains(message.GameId)))
                throw new InvalidOperationException("Recovery backlog includes a game owned by a different worker.");
            var replacement = _factory.CreateReplacement(current.WorkerId, assigned, restoreQueue);
            try { replacement.Start(); }
            catch
            {
                replacement.StopAndRevokeOwnership();
                throw;
            }

            _workers[workerId] = replacement;
            _recoveryPending.Remove(workerId);
            foreach (var gameId in replacement.AssignedGames)
            {
                _router.ReplaceIfOwned(gameId, current, replacement);
            }

            return true;
        }
    }

    public int RecoverFaultedWorkers()
    {
        string[] workerIds;
        lock (_gate)
        {
            workerIds = _workers.Keys.ToArray();
        }

        int recovered = 0;
        foreach (var id in workerIds)
        {
            if (TryRecoverFaultedWorker(id))
            {
                recovered++;
            }
        }

        return recovered;
    }
}

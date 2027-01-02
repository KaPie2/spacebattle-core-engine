namespace SpaceBattle.Lib.Server;

public sealed partial class GameServerRuntime
{
    public IReadOnlyList<WorkerView> Observe()
    {
        lock (_lifecycle)
        {
            var routes = _routes.Values.ToLookup(r => r.Owner);
            return _workers.Select(w => new WorkerView(w.Id, w.Generation, w.IsFaulted,
                w.Pending, w.Capacity, w.ExecutorCount, w.BusyExecutors,
                routes[w].Select(r => new GameView(r.Id, w.Id, r.Pending, w.Dispatcher.HasLease(r.Id),
                    CanAccept && r.CanReceive)).ToArray())).ToArray();
        }
    }

    private async Task MonitorAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(20, _monitorStop.Token);
                lock (_lifecycle) Recover();
            }
        }
        catch (OperationCanceledException) when (_monitorStop.IsCancellationRequested) { }
        catch (Exception error)
        {
            lock (_lifecycle) FailRecovery(error);
        }
    }

    private void Recover()
    {
        try { _supervisor.RecoverFaultedWorkers(); }
        finally
        {
            // Publish only replacements that the supervisor has successfully started.
            for (int index = 0; index < _workers.Length; index++)
            {
                var current = (WorkerHost)_supervisor.GetWorker(_workers[index].WorkerId);
                var existing = _workers[index];
                Guard.When(!ReferenceEquals(current, existing), () =>
                {
                    foreach (var route in _routes.Values.Where(route => route.Owner == existing))
                        route.Rebind(current);
                    _workers[index] = current;
                    Interlocked.Increment(ref _replacements);
                });
            }
        }
    }

    private void FailRecovery(Exception error)
    {
        _recoveryError ??= error;
        _phase = LifecyclePhase.Faulted;
        FailTransfers();
        foreach (var change in _changes.Values) change.Abort();
        _changes.Clear();
        foreach (var worker in _workers) worker.RequestStop();
        _recoveryFailure.TrySetResult(_recoveryError);
    }

    private sealed partial class WorkerHost
    {
        private readonly GameServerRuntime _runtime;
        private bool _disposed;
        public string WorkerId => Id;
        public int Generation { get; }
        public bool IsAlive => _state is not Faulted { JoinedPool: true } && Phase != LifecyclePhase.Stopped;
        public bool IsFaulted => Failure is not null;
        private IEnumerable<GameProxy> Owned => _runtime._routes.Values.Where(route => route.Owner == this);
        public IReadOnlyList<string> AssignedGames => Owned.Select(route => route.Id).ToArray();

        // Before the replacement starts, refill its inbox from the proxy ledger. Never charge twice.
        public bool TryEnqueue(GameCommandMessage message)
        {
            var canEnqueue = Phase == LifecyclePhase.Created && Pending < Capacity &&
                Dispatcher.TryEnqueue(_runtime._routes[message.GameId].Track(message));
            Guard.When(canEnqueue, () => Charge(1));
            return canEnqueue;
        }

        public IReadOnlyList<GameCommandMessage> DrainPendingCommands() =>
            Owned.SelectMany(route => route.Unfinished).ToArray();

        public void StopAndRevokeOwnership()
        {
            Abort();
            JoinAndDispose();
        }
    }

    private sealed class ReplacementFactory(GameServerRuntime runtime) : ISupervisedWorkerFactory
    {
        public ISupervisedWorker CreateReplacement(string workerId, IReadOnlyList<string> assignedGames,
            IReadOnlyList<GameCommandMessage> pendingCommands)
        {
            var previous = runtime._workers.Single(worker => worker.Id == workerId);
            Guard.Reject(previous.Generation >= runtime._maxWorkerReplacements,
                () => new InvalidOperationException("Worker recovery limit reached."));
            var next = runtime._createHost(workerId, assignedGames, previous.Generation + 1);
            try
            {
                foreach (var message in pendingCommands)
                    Guard.Require(next.TryEnqueue(message), () => new InvalidOperationException("Recovery backlog exceeds capacity."));
                return next;
            }
            catch
            {
                next.StopAndRevokeOwnership();
                throw;
            }
        }
    }
}

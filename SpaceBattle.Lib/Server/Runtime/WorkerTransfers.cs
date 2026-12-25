namespace SpaceBattle.Lib.Server;

public enum TransferResult { Transferred, AlreadyAssigned, InProgress, UnknownGame, UnknownWorker, TargetFull, Stopped }

public sealed record GameAssignment(string GameId, int Pending, bool Transferring, bool Running = false);
public sealed record WorkerStatus(string WorkerId, int Pending, int Capacity, int Executors,
    int BusyExecutors, IReadOnlyList<GameAssignment> Games)
{
    public LifecyclePhase Phase { get; init; } = LifecyclePhase.Running;
}
public sealed record WorkerMove(string GameId, string Source, string Target);

public interface IWorkerTransfers
{
    Task<TransferResult> TransferAsync(string gameId, string targetWorkerId);
    IReadOnlyList<WorkerStatus> Workers();
}

public sealed partial class GameServerRuntime
{
    public const int DefaultLateCommandCapacity = 32;
    private readonly int _lateCommandCapacity;
    private readonly Dictionary<string, GameProxy> _routes = new(StringComparer.Ordinal);
    private Dictionary<string, string>? _stoppedRoutes;

    public IReadOnlyDictionary<string, string> StoppedRoutes()
    {
        lock (_lifecycle)
        {
            if (_stoppedRoutes is null || _shutdown?.IsCompletedSuccessfully != true)
                throw new InvalidOperationException("Routes require successful shutdown after startup.");
            return new Dictionary<string, string>(_stoppedRoutes, StringComparer.Ordinal);
        }
    }
    private readonly Dictionary<string, TaskCompletionSource<TransferResult>> _transfers = new(StringComparer.Ordinal);

    public IReadOnlyList<WorkerStatus> Workers()
    {
        lock (_lifecycle)
        {
            var assignments = _routes.Values.ToLookup(route => route.Owner);
            return _workers.Select(worker => new WorkerStatus(worker.Id, worker.Pending, worker.Capacity,
                worker.ExecutorCount, worker.BusyExecutors, assignments[worker]
                    .Select(route => new GameAssignment(route.Id, route.Pending, _transfers.ContainsKey(route.Id),
                        worker.Dispatcher.HasLease(route.Id)))
                    .ToArray())
            { Phase = worker.Phase }).ToArray();
        }
    }

    public async Task<bool> TryBalanceAsync(WorkerMove move)
    {
        Task<TransferResult> transfer;
        lock (_lifecycle)
        {
            // Samples are advisory. A manual move, a completed command or shutdown wins the race.
            if (!CanAccept) return false;
            if (!_routes.TryGetValue(move.GameId, out var route) || route.Owner.Id != move.Source ||
                route.Pending == 0 || route.Owner.BusyExecutors < route.Owner.ExecutorCount) return false;
            var target = _workers.FirstOrDefault(worker => worker.Id == move.Target);
            if (target is null || target == route.Owner || target.BusyExecutors >= target.ExecutorCount ||
                target.Capacity - target.Pending < route.Pending ||
                _routes.Values.Count(r => r.Owner == target && r.Pending > 0) >= target.ExecutorCount) return false;
            transfer = route.Transfer(target, allowRunning: false);
        }
        return await transfer.ConfigureAwait(false) == TransferResult.Transferred;
    }

    public Task<TransferResult> TransferAsync(string gameId, string targetWorkerId)
    {
        lock (_lifecycle)
        {
            if (!CanAccept) return Task.FromResult(TransferResult.Stopped);
            if (!_routes.TryGetValue(gameId, out var route)) return Task.FromResult(TransferResult.UnknownGame);
            var target = _workers.FirstOrDefault(w => w.Id == targetWorkerId);
            return target is null ? Task.FromResult(TransferResult.UnknownWorker) : route.Transfer(target, allowRunning: true);
        }
    }

    private void FailTransfers()
    {
        foreach (var (gameId, transfer) in _transfers)
        {
            // This dispatcher cannot drain work stranded at a cancelled handoff.
            _routes[gameId].Owner.Abort();
            transfer.TrySetResult(TransferResult.Stopped);
        }
        _transfers.Clear();
    }

    // One stable address per game. Route changes and admission use the same lock.
    private sealed class GameProxy(GameServerRuntime server, string id, ScheduledGame game,
        WorkerHost source, Func<ICommand, Exception, ICommand> handler) : IWorkerInbox
    {
        private IRouteState _state = new Assigned();
        public string Id => id;
        public WorkerHost Owner { get; private set; } = source;
        public int Pending { get; private set; }

        public bool TryEnqueue(GameCommandMessage message)
        {
            if (Owner.Pending >= Owner.Capacity) return false;
            var tracked = new PendingCommand(message.Command, handler, Completed);
            if (!_state.Deliver(this, message with { Command = tracked })) return false;
            Owner.Charge(1);
            Pending++;
            return true;
        }

        private void Completed()
        {
            lock (server._lifecycle)
            {
                Pending--;
                Owner.Charge(-1);
            }
        }

        public Task<TransferResult> Transfer(WorkerHost target, bool allowRunning) =>
            _state.Transfer(this, target, allowRunning);

        private interface IRouteState
        {
            bool Deliver(GameProxy route, GameCommandMessage message);
            Task<TransferResult> Transfer(GameProxy route, WorkerHost target, bool allowRunning);
        }

        private sealed class Assigned : IRouteState
        {
            public bool Deliver(GameProxy route, GameCommandMessage message) =>
                route.Owner.Dispatcher.TryEnqueue(message);

            public Task<TransferResult> Transfer(GameProxy route, WorkerHost target, bool allowRunning)
            {
                if (route.Owner == target) return Task.FromResult(TransferResult.AlreadyAssigned);
                return route.Begin(target, allowRunning);
            }
        }

        private sealed class Moving(int capacity) : IRouteState
        {
            public Queue<ICommand> Late { get; } = new();

            public bool Deliver(GameProxy route, GameCommandMessage message)
            {
                if (Late.Count >= capacity) return false;
                Late.Enqueue(message.Command);
                return true;
            }

            public Task<TransferResult> Transfer(GameProxy route, WorkerHost target, bool allowRunning) =>
                Task.FromResult(TransferResult.InProgress);
        }

        private Task<TransferResult> Begin(WorkerHost target, bool allowRunning)
        {
            var moving = new Moving(server._lateCommandCapacity);
            // Admission and Offer both take _lifecycle, so neither can pass this marker before Moving is set.
            if (!Owner.Dispatcher.TryRequestRelease(id, allowRunning, () => Offer(target, moving)))
                return Task.FromResult(TransferResult.InProgress);
            var completion = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            server._transfers.Add(id, completion);
            _state = moving;
            return completion.Task;
        }

        private void Offer(WorkerHost target, Moving moving)
        {
            lock (server._lifecycle)
            {
                if (!server._transfers.ContainsKey(id)) return;
                target.Dispatcher.Post(id, () => Accept(target, moving));
            }
        }

        private void Accept(WorkerHost target, Moving moving)
        {
            lock (server._lifecycle)
            {
                if (!server._transfers.ContainsKey(id)) return;
                // Recheck on the destination dispatcher: late messages can increase the required quota.
                if (target.Capacity - target.Pending < Math.Max(1, Pending))
                {
                    Owner.Dispatcher.Post(id, () => Restore(moving));
                    return;
                }
                Install(target, moving, TransferResult.Transferred);
            }
        }

        private void Restore(Moving moving)
        {
            lock (server._lifecycle)
            {
                if (server._transfers.ContainsKey(id)) Install(Owner, moving, TransferResult.TargetFull);
            }
        }

        private void Install(WorkerHost destination, Moving moving, TransferResult result)
        {
            // The old lease has returned. This dispatcher alone can access the game now.
            while (moving.Late.TryDequeue(out var command)) game.Receive(command);
            destination.Dispatcher.Attach(id, game);
            Owner.Charge(-Pending);
            destination.Charge(Pending);
            Owner = destination;
            _state = new Assigned();
            server._transfers.Remove(id, out var completion);
            completion!.SetResult(result);
        }
    }
}

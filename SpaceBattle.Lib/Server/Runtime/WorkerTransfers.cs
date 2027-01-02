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
    private readonly int _controlCapacity;
    private readonly Dictionary<string, GameProxy> _routes = new(StringComparer.Ordinal);
    private Dictionary<string, string>? _stoppedRoutes;

    public IReadOnlyDictionary<string, string> StoppedRoutes()
    {
        lock (_lifecycle)
        {
            Guard.Require(_stoppedRoutes is not null && _shutdown?.IsCompletedSuccessfully == true,
                () => new InvalidOperationException("Routes require successful shutdown after startup."));
            return new Dictionary<string, string>(_stoppedRoutes!, StringComparer.Ordinal);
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
                    .Select(route => new GameAssignment(route.Id, route.Pending, _transfers.ContainsKey(route.Id) || _exports.ContainsKey(route.Id),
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
            var foundRoute = _routes.TryGetValue(move.GameId, out var route);
            var target = _workers.FirstOrDefault(worker => worker.Id == move.Target);
            var eligible = CanAccept
                && foundRoute
                && route!.Owner.Id == move.Source
                && route.Pending > 0
                && route.Owner.BusyExecutors >= route.Owner.ExecutorCount
                && target is not null
                && target != route.Owner
                && target.BusyExecutors < target.ExecutorCount
                && target.Capacity - target.Pending >= route.Pending
                && _routes.Values.Count(r => r.Owner == target && r.Pending > 0) < target.ExecutorCount;
            transfer = Guard.Match(eligible, () => route!.Transfer(target!, allowRunning: false), () => Task.FromResult(TransferResult.Stopped));
        }
        return await transfer.ConfigureAwait(false) == TransferResult.Transferred;
    }

    public Task<TransferResult> TransferAsync(string gameId, string targetWorkerId)
    {
        lock (_lifecycle)
        {
            var foundRoute = _routes.TryGetValue(gameId, out var route);
            var target = _workers.FirstOrDefault(w => w.Id == targetWorkerId);
            return !CanAccept
                ? Task.FromResult(TransferResult.Stopped)
                : !foundRoute
                    ? Task.FromResult(TransferResult.UnknownGame)
                    : target is null
                        ? Task.FromResult(TransferResult.UnknownWorker)
                        : route!.Transfer(target, allowRunning: true);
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
    private sealed class GameProxy(GameServerRuntime server, GameSession session,
        WorkerHost source, Func<ICommand, Exception, ICommand> handler) : IWorkerInbox
    {
        private IRouteState _state = new Assigned();
        private ScheduledGame _game = source.Dispatcher.RegisteredGame(session.Id);
        public string Id => session.Id;
        public WorkerHost Owner { get; private set; } = source;
        // One FIFO ledger per game follows its proxy, including late arrivals during transfer.
        private readonly Queue<GameCommandMessage> _unfinished = new();
        public IEnumerable<GameCommandMessage> Unfinished => _unfinished;
        public int Deferred { get; private set; }
        public int Pending => _unfinished.Count + Deferred;
        public void ChargeDeferred(int delta)
        {
            Deferred += delta;
            Owner.Charge(delta);
        }
        public bool CanReceive => Owner.Phase is LifecyclePhase.Created or LifecyclePhase.Running
            && !server._exports.ContainsKey(Id) && !server._changes.ContainsKey(Id)
            && Owner.Pending < Owner.Capacity && _state.HasRoom;

        public void Rebind(WorkerHost replacement)
        {
            Owner = replacement;
            replacement.Charge(Deferred);
            _game = replacement.Dispatcher.RegisteredGame(Id);
        }

        public GameCommandMessage Track(GameCommandMessage message) =>
            message with { Command = new PendingCommand(this, message.Command) };

        public bool TryEnqueue(GameCommandMessage message)
        {
            var accepted = CanReceive && _state.Deliver(this, Track(message));
            Guard.When(accepted, () =>
            {
                Owner.Charge(1);
                _unfinished.Enqueue(message);
            });
            return accepted;
        }

        private sealed class PendingCommand(GameProxy route, ICommand command) : ICommand
        {
            public void Execute() => route.Execute(command);
        }

        private void Execute(ICommand command)
        {
            bool faulted;
            lock (server._lifecycle) faulted = Owner.IsFaulted;
            Guard.When(!faulted, () =>
            {
                try { CommandExecution.Execute(command, handler); }
                finally
                {
                    try { session.Publish?.Invoke(Id); }
                    finally
                    {
                        lock (server._lifecycle)
                        {
                            _unfinished.Dequeue();
                            Owner.Charge(-1);
                            Guard.When(command is IChange, () =>
                            {
                                server._changes.Remove(Id);
                                ((IChange)command).Complete();
                            });
                        }
                    }
                }
            });
        }

        public Task<TransferResult> Transfer(WorkerHost target, bool allowRunning) =>
            server._exports.ContainsKey(Id) ? Task.FromResult(TransferResult.InProgress) :
            Owner.IsFaulted || target.IsFaulted ? Task.FromResult(TransferResult.Stopped)
                : _state.Transfer(this, target, allowRunning);

        public void WorkerFailed(WorkerHost failed) => _state.WorkerFailed(this, failed);

        private interface IRouteState
        {
            bool HasRoom => true;
            bool Deliver(GameProxy route, GameCommandMessage message);
            Task<TransferResult> Transfer(GameProxy route, WorkerHost target, bool allowRunning);
            void WorkerFailed(GameProxy route, WorkerHost failed) { }
        }

        private sealed class Assigned : IRouteState
        {
            public bool Deliver(GameProxy route, GameCommandMessage message) =>
                route.Owner.Dispatcher.TryEnqueue(message);

            public Task<TransferResult> Transfer(GameProxy route, WorkerHost target, bool allowRunning) =>
                route.Owner == target
                    ? Task.FromResult(TransferResult.AlreadyAssigned)
                    : route.Begin(target, allowRunning);
        }

        private sealed class Moving(int capacity) : IRouteState
        {
            public WorkerHost? OfferedTo { get; set; }
            public bool HasRoom => Late.Count < capacity;
            public Queue<ICommand> Late { get; } = new();

            public bool Deliver(GameProxy route, GameCommandMessage message)
            {
                var hasCapacity = Late.Count < capacity;
                Guard.When(hasCapacity, () => Late.Enqueue(message.Command));
                return hasCapacity;
            }

            public Task<TransferResult> Transfer(GameProxy route, WorkerHost target, bool allowRunning) =>
                Task.FromResult(TransferResult.InProgress);

            public void WorkerFailed(GameProxy route, WorkerHost failed)
            {
                var ownerFailed = route.Owner == failed;
                Guard.When(ownerFailed, () =>
                {
                    route._state = new Assigned();
                    route.CompleteTransfer(TransferResult.Stopped);
                });
                Guard.When(!ownerFailed && OfferedTo == failed, () => route.RollBack(this, TransferResult.Stopped));
            }
        }

        private bool IsActiveTransfer(Moving moving) =>
            _state == moving && server._transfers.ContainsKey(Id);

        private void CompleteTransfer(TransferResult result)
        {
            server._transfers.Remove(Id, out var transfer);
            transfer!.SetResult(result);
        }

        private Task<TransferResult> Begin(WorkerHost target, bool allowRunning)
        {
            // Imported games can outnumber the initial set. Reserve one control per active handoff.
            var moving = new Moving(server._lateCommandCapacity);
            // Admission and Offer both take _lifecycle, so neither can pass this marker before Moving is set.
            return Guard.Match(
                server._transfers.Count < server._controlCapacity
                    && Owner.Dispatcher.TryRequestRelease(Id, allowRunning, () => Offer(target, moving)),
                () =>
                {
                    var completion = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    server._transfers.Add(Id, completion);
                    _state = moving;
                    return completion.Task;
                },
                () => Task.FromResult(TransferResult.InProgress));
        }

        private void Offer(WorkerHost target, Moving moving)
        {
            lock (server._lifecycle)
            {
                Guard.When(IsActiveTransfer(moving), () =>
                {
                    Guard.When(target.IsFaulted, () => RollBack(moving, TransferResult.Stopped));
                    Guard.When(!target.IsFaulted, () =>
                    {
                        moving.OfferedTo = target;
                        target.Dispatcher.Post(Id, () => Accept(target, moving));
                    });
                });
            }
        }

        private void Accept(WorkerHost target, Moving moving)
        {
            lock (server._lifecycle)
            {
                Guard.When(IsActiveTransfer(moving), () =>
                {
                    // Recheck on the destination dispatcher: late messages can increase the required quota.
                    var hasQuota = target.Capacity - target.Pending >= Math.Max(1, Pending);
                    Guard.When(!hasQuota, () => RollBack(moving, TransferResult.TargetFull));
                    Guard.When(hasQuota, () => Install(target, moving, TransferResult.Transferred));
                });
            }
        }

        private void RollBack(Moving moving, TransferResult reason)
        {
            moving.OfferedTo = null;
            Owner.Dispatcher.Post(Id, () => Restore(moving, reason));
        }

        private void Restore(Moving moving, TransferResult reason)
        {
            lock (server._lifecycle)
            {
                Guard.When(IsActiveTransfer(moving), () => Install(Owner, moving, reason));
            }
        }

        private void Install(WorkerHost destination, Moving moving, TransferResult result)
        {
            // The old lease has returned. This dispatcher alone can access the game now.
            while (moving.Late.TryDequeue(out var command)) _game.Receive(command);
            destination.Dispatcher.Attach(Id, _game);
            Owner.Charge(-Pending);
            destination.Charge(Pending);
            Owner = destination;
            _state = new Assigned();
            CompleteTransfer(result);
        }
    }
}

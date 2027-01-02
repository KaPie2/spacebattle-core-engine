namespace SpaceBattle.Lib.Server;

/// <summary>Owns worker lifetimes and adapts the submission registry to GameCommandRouter.</summary>
public sealed partial class GameServerRuntime : IGameReceiverRegistry, IWorkerTransfers, IAsyncDisposable
{
    private readonly object _lifecycle = new();
    private readonly GameCommandRouter _router = new();
    private readonly Dictionary<string, ICommandReceiver> _receivers = new(StringComparer.Ordinal);
    private readonly WorkerHost[] _workers;
    private LifecyclePhase _phase = LifecyclePhase.Created;
    public LifecyclePhase Phase { get { lock (_lifecycle) return _phase; } }
    private bool CanAccept => _phase == LifecyclePhase.Running;
    private Task? _shutdown;
    private readonly int _maxWorkerReplacements;
    private readonly Func<string, IReadOnlyList<string>, int, WorkerHost> _createHost;
    private readonly WorkerSupervisor _supervisor;
    private readonly CancellationTokenSource _monitorStop = new();
    private Task? _monitor;
    public int RecoveredWorkerCount => Volatile.Read(ref _replacements);
    private Exception? _recoveryError;
    private int _replacements;
    private readonly TaskCompletionSource<Exception> _recoveryFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Exception> RecoveryFailure => _recoveryFailure.Task;

    public GameServerRuntime(int workerCount, int capacity, TimeSpan quantum,
        IReadOnlyList<GameSession> games, IGameScopeFactory scopes,
        Func<ICommand, Exception, ICommand> exceptionHandler, int executorsPerWorker = 1,
        int lateCommandCapacity = DefaultLateCommandCapacity, int maxWorkerReplacements = 3)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lateCommandCapacity);
        _lateCommandCapacity = lateCommandCapacity;
        ArgumentOutOfRangeException.ThrowIfNegative(maxWorkerReplacements);
        _maxWorkerReplacements = maxWorkerReplacements;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(executorsPerWorker);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantum, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(exceptionHandler);
        Guard.Reject(games.Any(game => string.IsNullOrWhiteSpace(game.Id) || game.Scope is null) ||
            games.Select(game => game.Id).Distinct(StringComparer.Ordinal).Count() != games.Count,
            () => new ArgumentException("Games need unique identifiers and scopes.", nameof(games)));

        var workerIds = Enumerable.Range(1, workerCount).Select(i => $"worker-{i}").ToArray();
        Guard.Reject(games.Any(game => game.WorkerId is { } id && !workerIds.Contains(id)),
            () => new ArgumentException("Game assigned to an unknown worker.", nameof(games)));
        _workers = new WorkerHost[workerCount];
        _supervisor = new WorkerSupervisor(_router, new ReplacementFactory(this));
        _controlCapacity = Math.Max(capacity, games.Count);
        _sessions = games.ToDictionary(game => game.Id);
        _handler = exceptionHandler;
        _schedule = Schedule;
        ScheduledGame Schedule(GameSession session) => new ScheduledGame(quantum, TimeProvider.System,
            command => new ScopedGameCommand(scopes, session.Scope, command),
            (_, error) => throw new InvalidOperationException("Command reaction failed.", error));
        _createHost = (id, ids, generation) => new WorkerHost(id, capacity,
            ids.ToDictionary(key => key, key => Schedule(_sessions[key])),
            scopes.Create(), exceptionHandler, executorsPerWorker, WorkerFailed, this, generation);

        for (int index = 0; index < workerCount; index++)
        {
            var assigned = games.Where((game, gameIndex) => game.WorkerId is { } id
                ? id == workerIds[index] : gameIndex % workerCount == index).ToArray();
            var host = _createHost(workerIds[index], assigned.Select(g => g.Id).ToArray(), 0);
            _workers[index] = host;
            foreach (var game in assigned)
            {
                var proxy = new GameProxy(this, game, host, exceptionHandler);
                _routes.Add(game.Id, proxy);
                _router.SetRoute(game.Id, proxy);
                _receivers.Add(game.Id, new RoutedReceiver(this, game.Id));
                foreach (var command in game.RestoredGame?.DrainPendingCommands() ?? Array.Empty<ICommand>())
                    Guard.Require(proxy.TryEnqueue(new GameCommandMessage(game.Id, command)),
                        () => new ArgumentException("Snapshot pending commands exceed worker capacity.", nameof(games)));
            }
            _supervisor.RegisterWorker(host);
        }
    }

    public int RunningWorkerCount
    {
        get { lock (_lifecycle) return _workers.Count(worker => worker.Phase == LifecyclePhase.Running); }
    }

    public bool TryGet(string gameId, out ICommandReceiver receiver)
    {
        lock (_lifecycle) return _receivers.TryGetValue(gameId, out receiver!);
    }

    public void Start()
    {
        lock (_lifecycle)
        {
            Guard.When(!CanAccept, () =>
            {
                Guard.Require(_phase == LifecyclePhase.Created, () => new InvalidOperationException($"Cannot start a {_phase} server."));
                try
                {
                    foreach (var worker in _workers) worker.Start();
                    _phase = LifecyclePhase.Running;
                    Guard.When(_maxWorkerReplacements > 0, () => _monitor = MonitorAsync());
                }
                catch
                {
                    _phase = LifecyclePhase.Faulted;
                    _shutdown = StopWorkersAsync();
                    throw;
                }
            });
        }
    }

    private void Receive(string gameId, RoutedReceiver address, ICommand command)
    {
        lock (_lifecycle)
        {
            Guard.Require(CanAccept, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
            var found = _receivers.TryGetValue(gameId, out var current);
            Guard.Require(found && ReferenceEquals(current, address),
                () => new InvalidOperationException(SubmissionReasons.UnknownGame));
            Guard.Reject(_exports.ContainsKey(gameId), () => new InvalidOperationException(SubmissionReasons.Migrating));
            Guard.Reject(_changes.ContainsKey(gameId), () => new InvalidOperationException(SubmissionReasons.ChangingGame));
            Guard.Require(_routes[gameId].Owner.Failure is null, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
            var result = _router.Route(gameId, command);
            Guard.Require(result == CommandRoutingResult.Accepted, () => new InvalidOperationException(
                result == CommandRoutingResult.QueueFull ? SubmissionReasons.QueueFull : SubmissionReasons.UnknownGame));
        }
    }

    public Task StopAsync()
    {
        lock (_lifecycle)
        {
            return _shutdown ??= BeginShutdown();
        }
    }

    private Task BeginShutdown()
    {
        var wasRunning = CanAccept;
        _phase = _phase == LifecyclePhase.Faulted ? LifecyclePhase.Faulted : LifecyclePhase.Stopping;
        return StopWorkersAsync(wasRunning);
    }

    private void WorkerFailed(WorkerHost failed, Exception error)
    {
        lock (_lifecycle)
        {
            failed.MarkFaulted(error);
            Guard.When(_maxWorkerReplacements > 0, () =>
            {
                foreach (var route in _routes.Values) route.WorkerFailed(failed);
            });
            Guard.When(_maxWorkerReplacements == 0, () => FailRecovery(error));
        }
    }

    private void RequestWorkersStop()
    {
        foreach (var worker in _workers) worker.RequestStop();
    }

    private bool DrainStep(bool wasRunning, Task transfers)
    {
        lock (_lifecycle)
        {
            return Guard.Match(
                _recoveryError is not null || !wasRunning,
                () => false,
                () =>
                {
                    Guard.When(transfers.IsCompleted, RequestWorkersStop);
                    var done = transfers.IsCompleted && _workers.All(worker => worker.Pending == 0);
                    Guard.When(!done && _maxWorkerReplacements > 0, Recover);
                    return !done;
                });
        }
    }

    private async Task StopWorkersAsync(bool wasRunning = false)
    {
        _monitorStop.Cancel();
        var transfers = Task.WhenAll(_transfers.Values.Select(t => t.Task));
        lock (_lifecycle) Guard.When(transfers.IsCompleted, RequestWorkersStop);
        // Keep recovering during shutdown, including when a transfer depends on a failed worker.
        await Task.Yield();
        await (_monitor ?? Task.CompletedTask).ConfigureAwait(false);
        try
        {
            while (DrainStep(wasRunning, transfers))
                await Task.Delay(5).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (_lifecycle) FailRecovery(error);
        }
        finally
        {
            foreach (var worker in _workers)
            {
                worker.JoinAndDispose();
                lock (_lifecycle) worker.MarkJoined();
            }
        }
        lock (_lifecycle)
        {
            var failures = _workers.Select(worker => worker.Failure).OfType<Exception>().ToList();
            Guard.When(_recoveryError is not null && !failures.Contains(_recoveryError), () => failures.Add(_recoveryError!));
            Guard.When(failures.Count > 0, () =>
            {
                _phase = LifecyclePhase.Faulted;
                throw new AggregateException("Game execution failed; pending work was not completed.", failures);
            });
            Guard.When(wasRunning, () => _stoppedRoutes = _routes.ToDictionary(pair => pair.Key, pair => pair.Value.Owner.Id));
            _phase = LifecyclePhase.Stopped;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class RoutedReceiver(GameServerRuntime server, string gameId) : ICommandReceiver, IProgramReceiver
    {
        public void Receive(ICommand command) => server.Receive(gameId, this, command);

        public IReservedCommands Begin(ICommand first, int count)
        {
            lock (server._lifecycle)
            {
                var found = server._routes.TryGetValue(gameId, out var route);
                Guard.Require(found, () => new InvalidOperationException(SubmissionReasons.UnknownGame));
                Guard.Reject(count > route!.Owner.Capacity - route.Owner.Pending,
                    () => new InvalidOperationException(SubmissionReasons.QueueFull));
                Receive(first);
                route.ChargeDeferred(count - 1);
                return new ReservedCommands(server, route, this, count - 1);
            }
        }
    }

    // The reservation belongs to the stable proxy. Transfer and recovery move
    // its charge with the game. Converting a slot never needs extra capacity.
    private sealed class ReservedCommands(GameServerRuntime server, GameProxy route,
        RoutedReceiver receiver, int remaining) : IReservedCommands
    {
        public void Receive(ICommand command)
        {
            lock (server._lifecycle)
            {
                Guard.Require(remaining > 0, () => new InvalidOperationException("No reserved commands."));
                route.ChargeDeferred(-1);
                try { receiver.Receive(command); }
                catch
                {
                    // Hold the charge through publication of the cancellation on shutdown.
                    route.ChargeDeferred(1);
                    throw;
                }
                remaining--;
            }
        }

        public void Dispose()
        {
            lock (server._lifecycle)
            {
                route.ChargeDeferred(-remaining);
                remaining = 0;
            }
        }
    }
}

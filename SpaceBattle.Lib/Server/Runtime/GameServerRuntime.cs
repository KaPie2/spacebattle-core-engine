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

    public GameServerRuntime(int workerCount, int capacity, TimeSpan quantum,
        IReadOnlyList<GameSession> games, IGameScopeFactory scopes,
        Func<ICommand, Exception, ICommand> exceptionHandler, int executorsPerWorker = 1,
        int lateCommandCapacity = DefaultLateCommandCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lateCommandCapacity);
        _lateCommandCapacity = lateCommandCapacity;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(executorsPerWorker);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantum, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(exceptionHandler);
        if (games.Any(game => string.IsNullOrWhiteSpace(game.Id) || game.Scope is null) ||
            games.Select(game => game.Id).Distinct(StringComparer.Ordinal).Count() != games.Count)
            throw new ArgumentException("Games need unique identifiers and scopes.", nameof(games));

        var workerIds = Enumerable.Range(1, workerCount).Select(i => $"worker-{i}").ToArray();
        if (games.Any(game => game.WorkerId is { } id && !workerIds.Contains(id)))
            throw new ArgumentException("Game assigned to an unknown worker.", nameof(games));
        _workers = new WorkerHost[workerCount];
        for (int index = 0; index < workerCount; index++)
        {
            var assigned = games.Where((game, gameIndex) => game.WorkerId is { } id
                ? id == workerIds[index] : gameIndex % workerCount == index).ToArray();
            var scheduled = assigned.ToDictionary(game => game.Id, game => new ScheduledGame(
                quantum, TimeProvider.System,
                command => new ScopedGameCommand(scopes, game.Scope, command), exceptionHandler));
            var host = new WorkerHost(workerIds[index], capacity, games.Count, scheduled,
                scopes.Create(), exceptionHandler, executorsPerWorker, WorkerFailed);
            _workers[index] = host;
            foreach (var game in assigned)
            {
                var proxy = new GameProxy(this, game.Id, scheduled[game.Id], host, exceptionHandler);
                _routes.Add(game.Id, proxy);
                _router.SetRoute(game.Id, proxy);
                _receivers.Add(game.Id, new RoutedReceiver(this, game.Id));
            }
        }
    }

    public int RunningWorkerCount
    {
        get { lock (_lifecycle) return _workers.Count(worker => worker.Phase == LifecyclePhase.Running); }
    }

    public bool TryGet(string gameId, out ICommandReceiver receiver) =>
        _receivers.TryGetValue(gameId, out receiver!);

    public void Start()
    {
        lock (_lifecycle)
        {
            if (CanAccept) return;
            if (_phase != LifecyclePhase.Created) throw new InvalidOperationException($"Cannot start a {_phase} server.");
            try
            {
                foreach (var worker in _workers) worker.Start();
                _phase = LifecyclePhase.Running;
            }
            catch
            {
                _phase = LifecyclePhase.Faulted;
                _shutdown = StopWorkersAsync();
                throw;
            }
        }
    }

    private void Receive(string gameId, ICommand command)
    {
        lock (_lifecycle)
        {
            if (!CanAccept) throw new InvalidOperationException(SubmissionReasons.ServerStopped);
            var result = _router.Route(gameId, command);
            if (result != CommandRoutingResult.Accepted)
                throw new InvalidOperationException(result == CommandRoutingResult.QueueFull
                    ? SubmissionReasons.QueueFull : SubmissionReasons.UnknownGame);
        }
    }

    public Task StopAsync()
    {
        lock (_lifecycle)
        {
            if (_shutdown is not null) return _shutdown;
            var wasRunning = CanAccept;
            if (_phase != LifecyclePhase.Faulted) _phase = LifecyclePhase.Stopping;
            return _shutdown = StopWorkersAsync(wasRunning);
        }
    }

    private void WorkerFailed(WorkerHost failed, Exception error)
    {
        lock (_lifecycle)
        {
            failed.MarkFaulted(error);
            _phase = LifecyclePhase.Faulted;
            FailTransfers();
            foreach (var worker in _workers) worker.RequestStop();
        }
    }

    private async Task StopWorkersAsync(bool wasRunning = false)
    {
        // Admission is closed under _lifecycle. A target with no work must not exit mid-transfer.
        await Task.WhenAll(_transfers.Values.Select(t => t.Task)).ConfigureAwait(false);
        lock (_lifecycle)
        {
            foreach (var worker in _workers) worker.RequestStop();
        }
        // Join only after closing admission. Never hold a lock required by game commands.
        await Task.Run(() =>
        {
            foreach (var worker in _workers)
            {
                worker.JoinAndDispose();
                lock (_lifecycle) worker.MarkJoined();
            }
            var failures = _workers.Select(worker => worker.Failure).OfType<Exception>().ToArray();
            if (failures.Length > 0) throw new AggregateException("Game execution failed; pending work was not completed.", failures);
        }).ConfigureAwait(false);
        lock (_lifecycle)
        {
            if (wasRunning) _stoppedRoutes = _routes.ToDictionary(pair => pair.Key, pair => pair.Value.Owner.Id);
            _phase = LifecyclePhase.Stopped;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class RoutedReceiver(GameServerRuntime server, string gameId) : ICommandReceiver
    {
        public void Receive(ICommand command) => server.Receive(gameId, command);
    }

    private sealed class PendingCommand(ICommand inner,
        Func<ICommand, Exception, ICommand> exceptionHandler, Action completed) : ICommand
    {
        public void Execute()
        {
            try { CommandExecution.Execute(inner, exceptionHandler); }
            finally { completed(); }
        }
    }
}

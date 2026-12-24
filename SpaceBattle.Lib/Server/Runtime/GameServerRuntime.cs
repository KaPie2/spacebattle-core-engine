using System.Collections.Concurrent;

namespace SpaceBattle.Lib.Server;

/// <summary>Owns worker lifetimes and adapts the submission registry to GameCommandRouter.</summary>
public sealed partial class GameServerRuntime : IGameReceiverRegistry, IWorkerTransfers, IAsyncDisposable
{
    private readonly object _lifecycle = new();
    private readonly GameCommandRouter _router = new();
    private readonly Dictionary<string, ICommandReceiver> _receivers = new(StringComparer.Ordinal);
    private readonly WorkerHost[] _workers;
    private bool _started;
    private bool _accepting;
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

        _workers = new WorkerHost[workerCount];
        for (int index = 0; index < workerCount; index++)
        {
            var assigned = games.Where((_, gameIndex) => gameIndex % workerCount == index).ToArray();
            var scheduled = assigned.ToDictionary(game => game.Id, game => new ScheduledGame(
                quantum, TimeProvider.System,
                command => new ScopedGameCommand(scopes, game.Scope, command), exceptionHandler));
            var host = new WorkerHost($"worker-{index + 1}", capacity, games.Count, scheduled,
                scopes.Create(), exceptionHandler, executorsPerWorker, FailTransfers);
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

    public int RunningWorkerCount => _workers.Count(worker => worker.IsRunning);

    public bool TryGet(string gameId, out ICommandReceiver receiver) =>
        _receivers.TryGetValue(gameId, out receiver!);

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_shutdown is not null) throw new InvalidOperationException("The runtime has stopped.");
            if (_started) return;
            try
            {
                foreach (var worker in _workers) worker.Start();
                _started = true;
                _accepting = true;
            }
            catch
            {
                _shutdown = StopWorkersAsync();
                throw;
            }
        }
    }

    private void Receive(string gameId, ICommand command)
    {
        lock (_lifecycle)
        {
            if (!_accepting || _workers.Any(worker => worker.Failure is not null)) throw new InvalidOperationException(SubmissionReasons.ServerStopped);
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
            _accepting = false;
            return _shutdown ??= StopWorkersAsync();
        }
    }

    private async Task StopWorkersAsync()
    {
        // Admission is closed under _lifecycle. A target with no work must not exit mid-transfer.
        await Task.WhenAll(_transfers.Values.Select(t => t.Task)).ConfigureAwait(false);
        foreach (var worker in _workers) worker.RequestStop();
        // Join only after closing admission. Never hold a lock required by game commands.
        await Task.Run(() =>
        {
            foreach (var worker in _workers) worker.JoinAndDispose();
            var failures = _workers.Select(worker => worker.Failure).OfType<Exception>().ToArray();
            if (failures.Length > 0) throw new AggregateException("Game execution failed; pending work was not completed.", failures);
        });
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class RoutedReceiver(GameServerRuntime server, string gameId) : ICommandReceiver
    {
        public void Receive(ICommand command) => server.Receive(gameId, command);
    }

    private sealed class WorkerHost
    {
        private readonly BlockingCollection<ICommand> _inbox;
        private readonly GameWorker _worker;
        private readonly GameThread _thread;
        private readonly GameExecutorPool _executors;
        private volatile Exception? _failure;
        public Exception? Failure => _failure;
        private readonly Action _onFailure;
        public string Id { get; }
        public int Capacity { get; }
        public int ExecutorCount { get; }
        public int BusyExecutors => _executors.Busy;
        public GameWorker Dispatcher => _worker;
        public int Pending => Volatile.Read(ref _pending);
        private int _pending;
        private volatile bool _stopping;
        private volatile bool _running;
        private bool _started;

        public WorkerHost(string id, int capacity, int gameCount, IReadOnlyDictionary<string, ScheduledGame> games,
            object initialScope, Func<ICommand, Exception, ICommand> exceptionHandler, int executorCount, Action onFailure)
        {
            Id = id;
            Capacity = capacity;
            ExecutorCount = executorCount;
            _onFailure = onFailure;
            // At most one outstanding control message per game. Commands still share the original quota.
            _inbox = new BlockingCollection<ICommand>((int)Math.Min(int.MaxValue, (long)capacity + gameCount));
            _executors = new GameExecutorPool(executorCount);
            _worker = new GameWorker(_inbox, games, exceptionHandler, executors: _executors);
            _thread = new GameThread(_inbox, exceptionHandler, initialScope);
            _thread.SetStrategy(Iterate);
        }

        public bool IsRunning => _running;

        public void Start()
        {
            _running = true;
            try { _executors.Start(); _thread.Start(); _started = true; }
            catch { _executors.StopAndJoin(); _running = false; throw; }
        }

        // All quota changes are serialized by the runtime's admission lock.
        public void Charge(int delta) => Volatile.Write(ref _pending, _pending + delta);

        private void Iterate()
        {
            try { _worker.RunIteration(); }
            catch (Exception error)
            {
                _failure = error;
                _onFailure();
                _thread.StopImmediately();
                return;
            }
            if (_stopping && Volatile.Read(ref _pending) == 0)
                _thread.StopImmediately();
        }

        public void RequestStop() => _stopping = true;

        public void JoinAndDispose()
        {
            if (_started) _thread.Join();
            _executors.Dispose();
            // A final quantum may return after the dispatcher observed pending == 0.
            while (_executors.TryComplete(out var completion))
                if (completion.Error is not null) _failure ??= completion.Error;
            _running = false;
            _inbox.Dispose();
        }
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

using System.Collections.Concurrent;

namespace SpaceBattle.Lib.Server;

/// <summary>Owns worker lifetimes and adapts the submission registry to GameCommandRouter.</summary>
public sealed class GameServerRuntime : IGameReceiverRegistry, IAsyncDisposable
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
        Func<ICommand, Exception, ICommand> exceptionHandler, int executorsPerWorker = 1)
    {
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
            var host = new WorkerHost(capacity, scheduled, scopes.Create(), exceptionHandler, executorsPerWorker);
            _workers[index] = host;
            foreach (var game in assigned)
            {
                _router.SetRoute(game.Id, host);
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

    private Task StopWorkersAsync()
    {
        foreach (var worker in _workers) worker.RequestStop();
        // Join only after closing admission. Never hold a lock required by game commands.
        return Task.Run(() =>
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

    private sealed class WorkerHost : IWorkerInbox
    {
        private readonly BlockingCollection<ICommand> _inbox;
        private readonly GameWorker _worker;
        private readonly GameThread _thread;
        private readonly GameExecutorPool _executors;
        private volatile Exception? _failure;
        public Exception? Failure => _failure;
        private readonly int _capacity;
        private readonly Func<ICommand, Exception, ICommand> _exceptionHandler;
        private int _pending;
        private volatile bool _stopping;
        private volatile bool _running;
        private bool _started;

        public WorkerHost(int capacity, IReadOnlyDictionary<string, ScheduledGame> games,
            object initialScope, Func<ICommand, Exception, ICommand> exceptionHandler, int executorCount)
        {
            _capacity = capacity;
            _exceptionHandler = exceptionHandler;
            _inbox = new BlockingCollection<ICommand>(capacity);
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

        public bool TryEnqueue(GameCommandMessage message)
        {
            // Admission is serialized by the runtime. Count ALL accepted commands,
            // including those already delivered from inbox to a game's private queue.
            if (_failure is not null || _stopping || Volatile.Read(ref _pending) >= _capacity) return false;
            Interlocked.Increment(ref _pending);
            bool accepted = false;
            try
            {
                accepted = _worker.TryEnqueue(message with
                {
                    Command = new PendingCommand(message.Command, _exceptionHandler,
                        () => Interlocked.Decrement(ref _pending))
                });
                return accepted;
            }
            finally
            {
                if (!accepted) Interlocked.Decrement(ref _pending);
            }
        }

        private void Iterate()
        {
            try { _worker.RunIteration(); }
            catch (Exception error)
            {
                _failure = error;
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

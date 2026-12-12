using System.Collections.Concurrent;

namespace SpaceBattle.Lib.Server;

/// <summary>Owns admission, worker supervision and graceful draining.</summary>
public sealed class GameServerRuntime : IGameReceiverRegistry, IAsyncDisposable
{
    private readonly object _lifecycle = new();
    private readonly GameCommandRouter _router = new();
    private readonly Dictionary<string, ICommandReceiver> _receivers = new(StringComparer.Ordinal);
    private readonly WorkerHost[] _workers;
    private readonly WorkerSupervisor _supervisor;
    private readonly CancellationTokenSource _monitorStop = new();
    private Task? _monitor;
    private bool _started;
    private bool _accepting;
    private Task? _shutdown;
    private Exception? _recoveryError;
    private int _replacements;
    private readonly TaskCompletionSource<Exception> _recoveryFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Exception> RecoveryFailure => _recoveryFailure.Task;

    public GameServerRuntime(int workerCount, int capacity, TimeSpan quantum,
        IReadOnlyList<GameSession> games, IGameScopeFactory scopes,
        Func<ICommand, Exception, ICommand> exceptionHandler)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantum, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(exceptionHandler);
        if (games.Any(game => string.IsNullOrWhiteSpace(game.Id) || game.Scope is null) ||
            games.Select(game => game.Id).Distinct(StringComparer.Ordinal).Count() != games.Count)
            throw new ArgumentException("Games need unique identifiers and scopes.", nameof(games));
        var workerIds = Enumerable.Range(0, workerCount).Select(index => $"worker-{index + 1}").ToArray();
        if (games.Any(game => game.WorkerId is not null && !workerIds.Contains(game.WorkerId)))
            throw new ArgumentException("Snapshot route does not match configured workers.", nameof(games));
        _workers = new WorkerHost[workerCount];
        _supervisor = new WorkerSupervisor(_router, new ReplacementFactory(this));
        for (int index = 0; index < workerCount; index++)
        {
            var assigned = games.Where((game, gameIndex) => game.WorkerId is { } id
                ? id == workerIds[index] : gameIndex % workerCount == index).ToArray();
            var host = new WorkerHost(workerIds[index], capacity, quantum, assigned, scopes.Create(), scopes, exceptionHandler);
            _workers[index] = host;
            foreach (var game in assigned)
            {
                foreach (var command in game.RestoredGame?.DrainPendingCommands() ?? Array.Empty<ICommand>())
                    if (!host.TryEnqueue(new GameCommandMessage(game.Id, command)))
                        throw new ArgumentException("Snapshot pending commands exceed worker capacity.", nameof(games));
                _receivers.Add(game.Id, new RoutedReceiver(this, game.Id));
            }
            _supervisor.RegisterWorker(host);
        }
    }

    public int RunningWorkerCount { get { lock (_lifecycle) return _workers.Count(worker => worker.IsAlive); } }
    public int RecoveredWorkerCount => Volatile.Read(ref _replacements);
    public bool TryGet(string gameId, out ICommandReceiver receiver) => _receivers.TryGetValue(gameId, out receiver!);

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
                _monitor = MonitorAsync();
            }
            catch
            {
                foreach (var worker in _workers) worker.StopAndRevokeOwnership();
                throw;
            }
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
                if (ReferenceEquals(current, _workers[index])) continue;
                _workers[index] = current;
                Interlocked.Increment(ref _replacements);
            }
        }
    }

    private void FailRecovery(Exception error)
    {
        _recoveryError ??= error;
        _accepting = false;
        _recoveryFailure.TrySetResult(_recoveryError);
    }

    private void Receive(string gameId, ICommand command)
    {
        lock (_lifecycle)
        {
            if (!_accepting) throw new InvalidOperationException(SubmissionReasons.ServerStopped);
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
            return _shutdown ??= Task.Run(StopWorkersAsync);
        }
    }

    private async Task StopWorkersAsync()
    {
        _monitorStop.Cancel();
        if (_monitor is not null) await _monitor;
        try
        {
            while (_started)
            {
                lock (_lifecycle)
                {
                    if (_recoveryError is not null) throw new InvalidOperationException("Worker recovery failed.", _recoveryError);
                    Recover();
                    if (_workers.All(worker => worker.PendingCount == 0)) break;
                }
                await Task.Delay(10);
            }
        }
        catch (Exception error)
        {
            lock (_lifecycle) FailRecovery(error);
            throw;
        }
        finally
        {
            foreach (var worker in _workers) worker.StopAndRevokeOwnership();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class RoutedReceiver(GameServerRuntime server, string gameId) : ICommandReceiver
    {
        public void Receive(ICommand command) => server.Receive(gameId, command);
    }

    private sealed class ReplacementFactory(GameServerRuntime runtime) : ISupervisedWorkerFactory
    {
        public ISupervisedWorker CreateReplacement(string workerId, IReadOnlyList<string> assignedGames,
            IReadOnlyList<GameCommandMessage> pendingCommands)
        {
            int index = Array.FindIndex(runtime._workers, worker => worker.WorkerId == workerId);
            var previous = runtime._workers[index];
            if (previous.Generation >= 3) throw new InvalidOperationException("Worker recovery limit reached.");
            var replacement = previous.CreateReplacement();
            foreach (var message in pendingCommands)
                if (!replacement.TryEnqueue(message)) throw new InvalidOperationException("Recovery backlog exceeds capacity.");
            return replacement;
        }
    }

    private sealed class WorkerHost : ISupervisedWorker
    {
        private readonly object _gate = new();
        private readonly BlockingCollection<ICommand> _inbox;
        private readonly GameWorker _worker;
        private readonly GameThread _thread;
        private readonly int _capacity;
        private readonly TimeSpan _quantum;
        private readonly GameSession[] _games;
        private readonly object _initialScope;
        private readonly IGameScopeFactory _scopes;
        private readonly Func<ICommand, Exception, ICommand> _handler;
        private readonly SortedDictionary<long, GameCommandMessage> _pending = new();
        private long _sequence;
        private volatile bool _alive;
        private volatile bool _faulted;
        private bool _revoked;
        private bool _started;
        private bool _disposed;
        private Exception? _fatalError;

        public WorkerHost(string id, int capacity, TimeSpan quantum, GameSession[] games, object initialScope,
            IGameScopeFactory scopes, Func<ICommand, Exception, ICommand> handler, int generation = 0)
        {
            WorkerId = id; _capacity = capacity; _quantum = quantum; _games = games;
            _initialScope = initialScope; _scopes = scopes; _handler = handler; Generation = generation;
            _inbox = new BlockingCollection<ICommand>(capacity);
            var scheduled = games.ToDictionary(game => game.Id, game => new ScheduledGame(quantum, TimeProvider.System,
                command => new ScopedGameCommand(scopes, game.Scope, command), handler));
            _worker = new GameWorker(_inbox, scheduled, handler);
            _thread = new GameThread(_inbox, handler, initialScope, error =>
            {
                _fatalError = error;
                _faulted = true;
                _alive = false;
            });
            _thread.SetStrategy(_worker.RunIteration);
        }

        public string WorkerId { get; }
        public int Generation { get; }
        public bool IsAlive => _alive;
        public bool IsFaulted => _faulted;
        public Exception? FatalError => _fatalError;
        public IReadOnlyList<string> AssignedGames => _games.Select(game => game.Id).ToArray();
        // Begun commands are never replayed: their finally block releases the reservation.
        public GameCommandMessage? InFlightCommand => null;
        public int PendingCount { get { lock (_gate) return _pending.Count; } }
        public WorkerHost CreateReplacement() => new(WorkerId, _capacity, _quantum, _games, _initialScope, _scopes, _handler, Generation + 1);

        public void Start()
        {
            _alive = true;
            try { _thread.Start(); _started = true; }
            catch { _alive = false; throw; }
        }

        public bool TryEnqueue(GameCommandMessage message)
        {
            lock (_gate)
            {
                if (_revoked || _faulted || _pending.Count >= _capacity) return false;
                long id = ++_sequence;
                _pending.Add(id, message);
                bool accepted = false;
                try
                {
                    accepted = _worker.TryEnqueue(message with { Command = new PendingCommand(this, id, message.Command) });
                    return accepted;
                }
                finally { if (!accepted) _pending.Remove(id); }
            }
        }

        public void StopAndRevokeOwnership()
        {
            lock (_gate) _revoked = true;
            _thread.StopImmediately();
            if (_started) _thread.Join();
            _alive = false;
            if (!_disposed) { _inbox.Dispose(); _disposed = true; }
        }

        public IReadOnlyList<GameCommandMessage> DrainPendingCommands()
        {
            lock (_gate)
            {
                var pending = _pending.Values.ToArray();
                _pending.Clear();
                return pending;
            }
        }

        private sealed class PendingCommand(WorkerHost host, long id, ICommand inner) : ICommand
        {
            public void Execute()
            {
                try { CommandExecution.Execute(inner, host._handler); }
                finally { lock (host._gate) host._pending.Remove(id); }
            }
        }
    }
}

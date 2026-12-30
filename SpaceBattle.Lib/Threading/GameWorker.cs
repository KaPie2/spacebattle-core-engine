using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

/// <summary>Owns game slots, delivers messages and dispatches exclusive quantum leases.</summary>
public sealed class GameWorker : IWorkerInbox
{
    private const int IdleWaitMilliseconds = 50;

    private readonly BlockingCollection<ICommand> _inbox;
    private readonly ConcurrentDictionary<string, ScheduledGame> _games;
    private readonly Func<ICommand, Exception, ICommand> _exceptionHandler;
    private readonly int _incomingBatchSize;
    private readonly GameScheduler _scheduler = new();
    private readonly GameExecutorPool? _executors;
    private readonly ConcurrentDictionary<string, Action> _controls = new(StringComparer.Ordinal);
    private readonly object _leaseGate = new();
    private readonly HashSet<IScheduledGame> _leased = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IScheduledGame> _releasing = new(ReferenceEqualityComparer.Instance);

    public GameWorker(
        BlockingCollection<ICommand> inbox,
        IReadOnlyDictionary<string, ScheduledGame> games,
        Func<ICommand, Exception, ICommand> exceptionHandler,
        int incomingBatchSize = 32,
        GameExecutorPool? executors = null)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(incomingBatchSize);

        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _games = new ConcurrentDictionary<string, ScheduledGame>(games, StringComparer.Ordinal);
        _exceptionHandler = exceptionHandler ?? throw new ArgumentNullException(nameof(exceptionHandler));
        _incomingBatchSize = incomingBatchSize;
        _executors = executors;

        foreach (var game in _games.Values)
        {
            _scheduler.NotifyReady(game);
        }
    }

    public bool TryEnqueue(GameCommandMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(message.GameId);
        ArgumentNullException.ThrowIfNull(message.Command);

        if (!_games.ContainsKey(message.GameId))
        {
            throw new InvalidOperationException($"Game '{message.GameId}' is not registered on this worker.");
        }

        return _inbox.TryAdd(new DeliverCommand(this, message));
    }

    // Only drained, unleased games cross this boundary. Slot cleanup stays on the dispatcher.
    private readonly ConcurrentQueue<ScheduledGame> _retired = new();

    internal void Retire(string id)
    {
        if (_games.TryRemove(id, out var game)) _retired.Enqueue(game);
    }

    internal void RegisterEmpty(string id, ScheduledGame game)
    {
        if (!_games.TryAdd(id, game)) throw new InvalidOperationException("Duplicate game.");
    }

    public void RunIteration()
    {
        if (_executors is not null)
        {
            while (TryTakeCompletion(out var completion))
            {
                _scheduler.Complete(completion.Slot, completion.Error is null);
                if (completion.Error is not null) throw new InvalidOperationException("Game executor failed.", completion.Error);
            }
        }
        while (_retired.TryDequeue(out var retired)) _scheduler.Release(retired, () => { });
        for (int received = 0; received < _incomingBatchSize && _inbox.TryTake(out var command); received++)
        {
            Process(command);
        }

        bool dispatched = false;
        if (_executors is null) dispatched = _scheduler.TryRunNext();
        else
        {
            while (_executors.HasAvailable && TryLease(out var slot))
            {
                _executors.Dispatch(slot);
                dispatched = true;
            }
        }
        if (!dispatched && _inbox.TryTake(out var nextCommand, _executors is null ? IdleWaitMilliseconds : 1))
        {
            Process(nextCommand);
        }
    }

    // Called by the dispatcher or, after it has joined, by the shutdown path.
    internal bool TryTakeCompletion(out GameExecutorPool.Completion completion)
    {
        if (!_executors!.TryComplete(out completion)) return false;
        lock (_leaseGate) _leased.Remove(completion.Slot.Game);
        return true;
    }

    private bool TryLease(out GameSlot slot)
    {
        lock (_leaseGate)
        {
            if (!_scheduler.TryLease(out slot, _releasing.Contains)) return false;
            _leased.Add(slot.Game);
            return true;
        }
    }

    internal ScheduledGame RegisteredGame(string id) => _games[id];

    internal bool HasLease(string id)
    {
        lock (_leaseGate) return _games.TryGetValue(id, out var game) && _leased.Contains(game);
    }

    // Dispatcher only: pending count alone does not prove that the quantum has returned its scope.
    public bool IsGameIdle(string id) => _scheduler.GetSlot(_games[id]).State == GameSlotState.Empty;

    internal void Post(string id, Action action)
    {
        if (!_controls.TryAdd(id, action)) throw new InvalidOperationException("Duplicate transfer control.");
        if (!_inbox.TryAdd(new Control(id, _controls)))
        {
            _controls.TryRemove(id, out _);
            throw new InvalidOperationException("No reserved control slot.");
        }
    }

    internal bool TryRequestRelease(string id, bool allowRunning, Action detached)
    {
        var game = _games[id];
        // A new quantum can start between the load sample and this request.
        lock (_leaseGate)
        {
            if (!allowRunning && _leased.Contains(game)) return false;
            _releasing.Add(game);
        }
        Post(id, () => _scheduler.Release(game, () =>
        {
            _games.TryRemove(id, out _);
            lock (_leaseGate) _releasing.Remove(game);
            detached();
        }));
        return true;
    }

    internal void Attach(string id, ScheduledGame game)
    {
        if (!_games.TryAdd(id, game)) throw new InvalidOperationException("Duplicate game.");
        _scheduler.NotifyReady(game);
    }

    private void Process(ICommand command)
    {
        // A broken handoff is a runtime failure, never an ordinary game exception.
        if (command is Control) command.Execute();
        else CommandExecution.Execute(command, _exceptionHandler);
    }

    private sealed class Control(string id, ConcurrentDictionary<string, Action> controls) : ICommand
    {
        public void Execute()
        {
            if (!controls.TryRemove(id, out var run)) throw new InvalidOperationException("Missing transfer control.");
            run();
        }
    }

    private sealed class DeliverCommand(GameWorker worker, GameCommandMessage message) : ICommand
    {
        public void Execute()
        {
            var game = worker._games[message.GameId];
            worker._scheduler.GetSlot(game).Receive(message.Command);
            worker._scheduler.NotifyReady(game);
        }
    }
}

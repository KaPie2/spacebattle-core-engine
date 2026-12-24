using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

/// <summary>Owns game slots, delivers messages and dispatches exclusive quantum leases.</summary>
public sealed class GameWorker : IWorkerInbox
{
    private const int IdleWaitMilliseconds = 50;

    private readonly BlockingCollection<ICommand> _inbox;
    private readonly Dictionary<string, ScheduledGame> _games;
    private readonly Func<ICommand, Exception, ICommand> _exceptionHandler;
    private readonly int _incomingBatchSize;
    private readonly GameScheduler _scheduler = new();
    private readonly GameExecutorPool? _executors;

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
        _games = new Dictionary<string, ScheduledGame>(games, StringComparer.Ordinal);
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

    public void RunIteration()
    {
        if (_executors is not null)
        {
            while (_executors.TryComplete(out var completion))
            {
                _scheduler.Complete(completion.Slot, completion.Error is null);
                if (completion.Error is not null) throw new InvalidOperationException("Game executor failed.", completion.Error);
            }
        }
        for (int received = 0; received < _incomingBatchSize && _inbox.TryTake(out var command); received++)
        {
            CommandExecution.Execute(command, _exceptionHandler);
        }

        bool dispatched = false;
        if (_executors is null) dispatched = _scheduler.TryRunNext();
        else
        {
            while (_executors.HasAvailable && _scheduler.TryLease(out var slot))
            {
                _executors.Dispatch(slot);
                dispatched = true;
            }
        }
        if (!dispatched && _inbox.TryTake(out var nextCommand, _executors is null ? IdleWaitMilliseconds : 1))
        {
            CommandExecution.Execute(nextCommand, _exceptionHandler);
        }
    }

    // Dispatcher only: pending count alone does not prove that the quantum has returned its scope.
    public bool IsGameIdle(string id) => _scheduler.GetSlot(_games[id]).State == GameSlotState.Empty;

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

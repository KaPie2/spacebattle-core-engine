using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

public enum InFlightCommandPolicy
{
    FailUnknown,
    Requeue
}

public interface ISupervisedWorker : IWorkerInbox
{
    string WorkerId { get; }
    bool IsAlive { get; }
    bool IsFaulted { get; }
    Exception? FatalError { get; }
    IReadOnlyList<string> AssignedGames { get; }
    GameCommandMessage? InFlightCommand { get; }
    IReadOnlyList<GameCommandMessage> DrainPendingCommands();
    void Start();
    void StopAndRevokeOwnership();
}

public interface ISupervisedWorkerFactory
{
    ISupervisedWorker CreateReplacement(
        string workerId,
        IReadOnlyList<string> assignedGames,
        IReadOnlyList<GameCommandMessage> pendingCommands);
}

/// <summary>Наблюдает за рабочими потоками и заменяет только фатально завершившиеся воркеры без двойного владения.</summary>
public sealed class WorkerSupervisor
{
    private readonly object _gate = new();
    private readonly GameCommandRouter _router;
    private readonly ISupervisedWorkerFactory _factory;
    private readonly InFlightCommandPolicy _inFlightPolicy;
    private readonly Action<GameCommandMessage, Exception?>? _onUnresolvedInFlight;
    private readonly Dictionary<string, ISupervisedWorker> _workers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<GameCommandMessage>> _recoveryPending = new(StringComparer.Ordinal);

    public WorkerSupervisor(
        GameCommandRouter router,
        ISupervisedWorkerFactory factory,
        InFlightCommandPolicy inFlightPolicy = InFlightCommandPolicy.FailUnknown,
        Action<GameCommandMessage, Exception?>? onUnresolvedInFlight = null)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _inFlightPolicy = inFlightPolicy;
        _onUnresolvedInFlight = onUnresolvedInFlight;
    }

    public void RegisterWorker(ISupervisedWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);

        lock (_gate)
        {
            if (_workers.ContainsKey(worker.WorkerId))
            {
                throw new ArgumentException($"Воркер '{worker.WorkerId}' уже зарегистрирован.", nameof(worker));
            }

            _workers.Add(worker.WorkerId, worker);
            foreach (var gameId in worker.AssignedGames)
            {
                _router.SetRoute(gameId, worker);
            }
        }
    }

    public ISupervisedWorker GetWorker(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        lock (_gate)
        {
            return _workers[workerId];
        }
    }

    public bool TryRecoverFaultedWorker(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        lock (_gate)
        {
            if (!_workers.TryGetValue(workerId, out var current))
            {
                return false;
            }

            // Живой (даже медленный/зависший) или штатно остановленный воркер не заменяется вторым владельцем.
            if (current.IsAlive || !current.IsFaulted)
            {
                return false;
            }

            current.StopAndRevokeOwnership();

            if (!_recoveryPending.TryGetValue(workerId, out var restoreQueue))
            {
                var pending = new List<GameCommandMessage>();
                if (current.InFlightCommand is { } inFlight)
                {
                    if (_inFlightPolicy == InFlightCommandPolicy.Requeue)
                    {
                        pending.Add(inFlight);
                    }
                    else
                    {
                        _onUnresolvedInFlight?.Invoke(inFlight, current.FatalError);
                    }
                }

                pending.AddRange(current.DrainPendingCommands());
                restoreQueue = pending;
                _recoveryPending.Add(workerId, restoreQueue);
            }

            var replacement = _factory.CreateReplacement(current.WorkerId, current.AssignedGames, restoreQueue);
            try { replacement.Start(); }
            catch
            {
                replacement.StopAndRevokeOwnership();
                throw;
            }

            _workers[workerId] = replacement;
            _recoveryPending.Remove(workerId);
            foreach (var gameId in replacement.AssignedGames)
            {
                _router.SetRoute(gameId, replacement);
            }

            return true;
        }
    }

    public int RecoverFaultedWorkers()
    {
        string[] workerIds;
        lock (_gate)
        {
            workerIds = _workers.Keys.ToArray();
        }

        int recovered = 0;
        foreach (var id in workerIds)
        {
            if (TryRecoverFaultedWorker(id))
            {
                recovered++;
            }
        }

        return recovered;
    }
}

/// <summary>Потоковый воркер с отслеживанием падений, команды в исполнении и отзыва владения.</summary>
public sealed class SupervisedGameThreadWorker : ISupervisedWorker
{
    private readonly BlockingCollection<GameCommandMessage> _inbox;
    private readonly Action<GameCommandMessage> _executeMessage;
    private readonly Action<ISupervisedWorker>? _onTerminated;
    private readonly Thread _thread;
    private volatile bool _revoked;
    private volatile bool _isAlive;
    private volatile bool _isFaulted;
    private volatile bool _started;
    private Exception? _fatalError;
    private GameCommandMessage? _inFlight;

    public SupervisedGameThreadWorker(
        string workerId,
        IReadOnlyList<string> assignedGames,
        Action<GameCommandMessage> executeMessage,
        int capacity = 128,
        Action<ISupervisedWorker>? onTerminated = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        ArgumentNullException.ThrowIfNull(assignedGames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        WorkerId = workerId;
        AssignedGames = assignedGames.ToArray();
        _executeMessage = executeMessage ?? throw new ArgumentNullException(nameof(executeMessage));
        _onTerminated = onTerminated;
        _inbox = new BlockingCollection<GameCommandMessage>(capacity);
        _thread = new Thread(RunLoop) { IsBackground = true };
    }

    public string WorkerId { get; }
    public bool IsAlive => _isAlive;
    public bool IsFaulted => _isFaulted;
    public Exception? FatalError => _fatalError;
    public IReadOnlyList<string> AssignedGames { get; }
    public GameCommandMessage? InFlightCommand => _inFlight;

    public void Start()
    {
        if (_started || _revoked)
        {
            return;
        }

        _started = true;
        _isAlive = true;
        _thread.Start();
    }

    public bool TryEnqueue(GameCommandMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_revoked)
        {
            return false;
        }

        try
        {
            return !_inbox.IsAddingCompleted && _inbox.TryAdd(message);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public IReadOnlyList<GameCommandMessage> DrainPendingCommands()
    {
        var items = new List<GameCommandMessage>();
        while (_inbox.TryTake(out var item))
        {
            items.Add(item);
        }

        return items;
    }

    public void StopAndRevokeOwnership()
    {
        _revoked = true;
        _inbox.CompleteAdding();
        if (_started && Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
        _isAlive = false;
    }

    private void RunLoop()
    {
        try
        {
            foreach (var message in _inbox.GetConsumingEnumerable())
            {
                if (_revoked)
                {
                    break;
                }

                _inFlight = message;
                _executeMessage(message);
                _inFlight = null;
            }
        }
        catch (Exception ex)
        {
            _fatalError = ex;
            _isFaulted = true;
            _revoked = true;
            _inbox.CompleteAdding();
        }
        finally
        {
            _isAlive = false;
            _onTerminated?.Invoke(this);
        }
    }
}

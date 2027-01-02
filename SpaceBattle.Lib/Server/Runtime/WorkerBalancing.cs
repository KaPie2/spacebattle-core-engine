namespace SpaceBattle.Lib.Server;

public interface IWorkerBalanceStrategy
{
    WorkerMove? Select(IReadOnlyList<WorkerStatus> workers);
}

/// <summary>Reduce the number of games waiting for an executor, regardless of command duration.</summary>
public sealed class SpareExecutorStrategy : IWorkerBalanceStrategy
{
    public WorkerMove? Select(IReadOnlyList<WorkerStatus> workers)
    {
        var targets = workers.Where(w => w.Phase == LifecyclePhase.Running && w.BusyExecutors < w.Executors &&
                w.Games.Count(g => g.Pending > 0) < w.Executors)
            .OrderBy(w => w.Pending).ThenBy(w => w.WorkerId, StringComparer.Ordinal).ToArray();

        return (
            from source in workers
            where source.Phase == LifecyclePhase.Running && source.BusyExecutors == source.Executors
            orderby source.Pending descending, source.WorkerId
            from game in source.Games
            where game.Pending > 0 && !game.Running && !game.Transferring
            orderby game.Pending descending, game.GameId
            let target = targets.FirstOrDefault(w => w.Capacity - w.Pending >= game.Pending)
            where target is not null
            select new WorkerMove(game.GameId, source.WorkerId, target.WorkerId))
            .FirstOrDefault();
    }
}

/// <summary>Single observer. Require sustained pressure on the same pair, even if quanta rotate.</summary>
public sealed class WorkerBalancer
{
    private readonly IWorkerBalanceStrategy _strategy;
    private readonly int _requiredSamples;
    private readonly TimeSpan _cooldown;
    private readonly TimeProvider _clock;
    private long? _lastAttempt;
    private (string Source, string Target)? _previous;
    private int _samples;

    public WorkerBalancer(IWorkerBalanceStrategy strategy, int requiredSamples, TimeSpan cooldown, TimeProvider clock)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requiredSamples);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(cooldown, TimeSpan.Zero);
        _strategy = strategy;
        _requiredSamples = requiredSamples;
        _cooldown = cooldown;
        _clock = clock;
    }

    public WorkerMove? Observe(IReadOnlyList<WorkerStatus> workers)
    {
        bool coolingDown = _lastAttempt is long last && _clock.GetElapsedTime(last) < _cooldown;
        return coolingDown ? null : EvaluateMove(_strategy.Select(workers));
    }

    private WorkerMove? EvaluateMove(WorkerMove? move) =>
        move is null
            ? ResetSamples()
            : AdvancePair(move);

    private WorkerMove? ResetSamples()
    {
        _samples = 0;
        return null;
    }

    private WorkerMove? AdvancePair(WorkerMove move)
    {
        var pair = (move.Source, move.Target);
        _samples = _previous == pair ? _samples + 1 : 1;
        _previous = pair;
        bool ready = _samples >= _requiredSamples;
        Guard.When(ready, () =>
        {
            _samples = 0;
            _lastAttempt = _clock.GetTimestamp();
        });
        return ready ? move : null;
    }
}

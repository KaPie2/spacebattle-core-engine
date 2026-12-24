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
        if (targets.Length == 0) return null;

        var sources = workers.Where(w => w.Phase == LifecyclePhase.Running && w.BusyExecutors == w.Executors)
            .OrderByDescending(w => w.Pending).ThenBy(w => w.WorkerId, StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var waiting = source.Games.Where(g => g.Pending > 0 && !g.Running && !g.Transferring)
                .OrderByDescending(g => g.Pending).ThenBy(g => g.GameId, StringComparer.Ordinal);
            foreach (var game in waiting)
            {
                var target = targets.FirstOrDefault(w => w.Capacity - w.Pending >= game.Pending);
                if (target is not null) return new WorkerMove(game.GameId, source.WorkerId, target.WorkerId);
            }
        }
        return null;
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
        if (_lastAttempt is long last && _clock.GetElapsedTime(last) < _cooldown) return null;
        var move = _strategy.Select(workers);
        if (move is null)
        {
            _samples = 0;
            return null;
        }
        var pair = (move.Source, move.Target);
        _samples = _previous == pair ? _samples + 1 : 1;
        _previous = pair;
        if (_samples < _requiredSamples) return null;

        _samples = 0;
        _lastAttempt = _clock.GetTimestamp();
        return move;
    }
}

using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

internal sealed class BalancingOptions
{
    public bool Enabled { get; init; }
    public int IntervalMilliseconds { get; init; } = 1000;
    public int RequiredSamples { get; init; } = 3;
    public int CooldownSeconds { get; init; } = 30;
}

internal sealed class WorkerBalancingService(GameServerRuntime runtime, WorkerBalancer balancer,
    TimeSpan interval, ILogger<WorkerBalancingService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var move = balancer.Observe(runtime.Workers());
            if (move is null) continue;
            if (await runtime.TryBalanceAsync(move))
                logger.LogInformation("Balanced game {GameId} from {Source} to {Target}", move.GameId, move.Source, move.Target);
            else
                logger.LogDebug("Skipped balance of {GameId} from {Source} to {Target}", move.GameId, move.Source, move.Target);
        }
    }
}

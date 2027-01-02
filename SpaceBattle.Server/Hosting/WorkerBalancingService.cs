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
            await (balancer.Observe(runtime.Workers()) is { } move
                ? TryBalanceMoveAsync(move)
                : Task.CompletedTask);
        }
    }

    private async Task TryBalanceMoveAsync(WorkerMove move)
    {
        var balanced = await runtime.TryBalanceAsync(move);
        Action logOutcome = balanced
            ? () => logger.LogInformation("Balanced game {GameId} from {Source} to {Target}", move.GameId, move.Source, move.Target)
            : () => logger.LogDebug("Skipped balance of {GameId} from {Source} to {Target}", move.GameId, move.Source, move.Target);
        logOutcome();
    }
}

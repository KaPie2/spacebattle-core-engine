using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class GameServerLifetime(GameServerRuntime runtime, Func<Task>? stop = null) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        runtime.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => stop?.Invoke() ?? runtime.StopAsync();
}

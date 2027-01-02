using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class ServerApplication
{
    public static WebApplication Build(WebApplicationBuilder builder, GameServerRuntime runtime,
        CommandSubmissionService submissions, ResultChannelRegistry? results = null, TimeSpan? resultSendTimeout = null,
        Func<Task>? afterStop = null, ServerMigrationService? migration = null)
    {
        var timeout = resultSendTimeout ?? TimeSpan.FromSeconds(5);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        var stoppingGate = new object();
        Task? stopping = null;
        Task Stop()
        {
            lock (stoppingGate)
            {
                migration?.StopAccepting();
                results?.StopAccepting();
                return stopping ??= Drain();
            }
        }
        async Task Drain()
        {
            try { await runtime.StopAsync(); }
            catch (Exception failure)
            {
                await (results is not null ? AbortOrThrowAggregateAsync(results, timeout, failure) : Task.CompletedTask);
                throw;
            }
            await (results?.DrainAsync(timeout) ?? Task.CompletedTask);
            migration?.EnsureSnapshotSafe();
            await (afterStop?.Invoke() ?? Task.CompletedTask);
        }
        builder.Services.AddTransient<IHostedService>(_ => new GameServerLifetime(runtime, Stop));
        var balancing = builder.Configuration.GetSection("GameServer:Balancing").Get<BalancingOptions>();
        Guard.When(balancing is { Enabled: true }, () =>
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(balancing!.IntervalMilliseconds);
            var balancer = new WorkerBalancer(new SpareExecutorStrategy(), balancing.RequiredSamples,
                TimeSpan.FromSeconds(balancing.CooldownSeconds), TimeProvider.System);
            builder.Services.AddHostedService(services => new WorkerBalancingService(runtime, balancer,
                TimeSpan.FromMilliseconds(balancing.IntervalMilliseconds),
                services.GetRequiredService<ILogger<WorkerBalancingService>>()));
        });
        builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = 16 * 1024);
        var control = builder.Configuration["WorkerControl:Key"] is { } key ? new WorkerEndpoints(key) : null;
        var app = builder.Build();
        async Task ObserveRecoveryFailure()
        {
            try { await runtime.RecoveryFailure.WaitAsync(app.Lifetime.ApplicationStopping); }
            catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested) { return; }
            results?.AbortAll();
            app.Lifetime.StopApplication();
        }
        _ = ObserveRecoveryFailure();
        // Closing admission as soon as shutdown begins also covers still-open connections.
        app.Lifetime.ApplicationStopping.Register(() => { _ = Stop(); });
        Guard.When(results is not null, () =>
        {
            app.UseWebSockets();
            app.MapGet("/ws/results", new ResultWebSocketEndpoint(results!, timeout).Handle);
        });
        app.MapPost("/commands", new CommandEndpoint(submissions, migration).Handle)
            .WithMetadata(new PlayerAction());
        control?.Map(app, runtime);
        return app;
    }

    private static async Task AbortOrThrowAggregateAsync(
        ResultChannelRegistry results,
        TimeSpan timeout,
        Exception failure)
    {
        try { await results.AbortAsync(timeout); }
        catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
    }
}

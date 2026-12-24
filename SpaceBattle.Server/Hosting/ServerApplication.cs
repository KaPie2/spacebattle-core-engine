using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class ServerApplication
{
    public static WebApplication Build(WebApplicationBuilder builder, GameServerRuntime runtime,
        CommandSubmissionService submissions, ResultChannelRegistry? results = null, TimeSpan? resultSendTimeout = null)
    {
        var timeout = resultSendTimeout ?? TimeSpan.FromSeconds(5);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        var stoppingGate = new object();
        Task? stopping = null;
        Task Stop()
        {
            lock (stoppingGate)
            {
                results?.StopAccepting();
                return stopping ??= Drain();
            }
        }
        async Task Drain()
        {
            await runtime.StopAsync();
            if (results is not null) await results.DrainAsync(timeout);
        }
        builder.Services.AddTransient<IHostedService>(_ => new GameServerLifetime(runtime, Stop));
        var balancing = builder.Configuration.GetSection("GameServer:Balancing").Get<BalancingOptions>();
        if (balancing is { Enabled: true })
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(balancing.IntervalMilliseconds);
            var balancer = new WorkerBalancer(new SpareExecutorStrategy(), balancing.RequiredSamples,
                TimeSpan.FromSeconds(balancing.CooldownSeconds), TimeProvider.System);
            builder.Services.AddHostedService(services => new WorkerBalancingService(runtime, balancer,
                TimeSpan.FromMilliseconds(balancing.IntervalMilliseconds),
                services.GetRequiredService<ILogger<WorkerBalancingService>>()));
        }
        builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = 16 * 1024);
        var control = builder.Configuration["WorkerControl:Key"] is { } key ? new WorkerEndpoints(key) : null;
        var app = builder.Build();
        // Closing admission as soon as shutdown begins also covers still-open connections.
        app.Lifetime.ApplicationStopping.Register(() => { _ = Stop(); });
        if (results is not null)
        {
            app.UseWebSockets();
            app.MapGet("/ws/results", new ResultWebSocketEndpoint(results, timeout).Handle);
        }
        app.MapPost("/commands", new CommandEndpoint(submissions).Handle);
        control?.Map(app, runtime);
        return app;
    }
}

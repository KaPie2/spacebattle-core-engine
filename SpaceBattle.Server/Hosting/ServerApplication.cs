using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class ServerApplication
{
    public static WebApplication Build(WebApplicationBuilder builder, GameServerRuntime runtime,
        CommandSubmissionService submissions, ResultChannelRegistry? results = null, TimeSpan? resultSendTimeout = null,
        Func<Task>? afterStop = null, ServerMigrationService? migration = null, MigrationOptions? migrationOptions = null)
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
                migration?.StopAccepting();
                return stopping ??= Drain();
            }
        }
        async Task Drain()
        {
            await runtime.StopAsync();
            if (results is not null) await results.DrainAsync(timeout);
            if (afterStop is not null) await afterStop();
        }
        builder.Services.AddTransient<IHostedService>(_ => new GameServerLifetime(runtime, Stop));
        builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = 16 * 1024);
        var app = builder.Build();
        // Closing admission as soon as shutdown begins also covers still-open connections.
        app.Lifetime.ApplicationStopping.Register(() => { _ = Stop(); });
        if (results is not null)
        {
            app.UseWebSockets();
            app.MapGet("/ws/results", new ResultWebSocketEndpoint(results, timeout).Handle);
        }
        app.MapPost("/commands", new CommandEndpoint(submissions, migration is null ? null : migration.SubmitAsync).Handle);
        if (migration is not null && migrationOptions is not null) MigrationEndpoints.Map(app, migrationOptions, migration);
        return app;
    }
}

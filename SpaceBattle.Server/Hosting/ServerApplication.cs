using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class ServerApplication
{
    public static WebApplication Build(WebApplicationBuilder builder, GameServerRuntime runtime,
        CommandSubmissionService submissions)
    {
        builder.Services.AddTransient<IHostedService>(_ => new GameServerLifetime(runtime));
        builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = 16 * 1024);
        var app = builder.Build();
        // Closing admission as soon as shutdown begins also covers still-open connections.
        app.Lifetime.ApplicationStopping.Register(() => { _ = runtime.StopAsync(); });
        app.MapPost("/commands", new CommandEndpoint(submissions).Handle);
        return app;
    }
}

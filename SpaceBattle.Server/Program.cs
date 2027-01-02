using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("GameServer").Get<GameServerOptions>()
    ?? throw new InvalidOperationException("GameServer configuration is required.");

using var demoCertificate = LaptopDemo.Configure(builder, options);
var scopes = new GameScopeFactory(() =>
{
    new RegisterIoCDependencyExceptionHandler().Execute();
    Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log",
        (Func<object[], object>)(_ => (Action<string>)Console.WriteLine)).Execute();
});
var games = new ConfiguredGameFactory(scopes, Console.WriteLine)
{
    FollowHeading = options.FollowHeading,
    DefaultRules = options.LoadConfiguredRules(),
    DefaultCommands = options.LoadConfiguredCommands()
};
Func<ICommand, Exception, ICommand> handler =
    (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);
var settings = builder.Configuration.GetSection("Migration").Get<MigrationOptions>();
options.AllowEmptyGames = settings is not null;
var recovery = new ServerRecoveryBootstrap(options, games, scopes, handler);
var sessions = recovery.CreateSessions();
await using var runtime = new GameServerRuntime(options.WorkerCount, options.QueueCapacity,
    TimeSpan.FromMilliseconds(options.QuantumMilliseconds), sessions, scopes, handler, options.ExecutorsPerWorker,
    options.LateCommandCapacity);
var results = new ResultChannelRegistry(options.MaxResultConnections, options.ResultCapacity);
var tracking = new CommandResultTracking(results, handler, error => Console.Error.WriteLine(error));
var validator = new ConfiguredRequestValidator(options.Games);
var submissions = new CommandSubmissionService(validator,
    games.CreateCommandFactory(), runtime, tracking);
var modes = new GameModeRegistry(options, games, submissions);
games.OnGameFinished = (gameId, _) => modes.FinishGame(gameId);
using var transport = settings is null ? null : new HttpMigrationTransport(settings, options.ServerId);
var migration = settings is null ? null : new ServerMigrationService(settings, options, runtime, games, validator,
    submissions, transport!, modes, results);
await using var app = ServerApplication.Build(builder, runtime, submissions, results,
    TimeSpan.FromMilliseconds(options.ResultSendTimeoutMilliseconds), () =>
    {
        modes.StopAll();
        return recovery.SaveAfterStopAsync(runtime, modes);
    }, migration);
Guard.When(demoCertificate is not null, () =>
{
    app.Use(async (context, next) =>
    {
        var blockedPort = context.Connection.LocalPort == 5443 && !context.Request.Path.StartsWithSegments("/internal/transfers");
        Guard.When(blockedPort, () => context.Response.StatusCode = 404);
        await (blockedPort ? Task.CompletedTask : next());
    });
});
recovery.RestoreModes(modes, app.Lifetime);
app.MapMonitorAccess();
var play = migration is null ? null : MigrationEndpoints.Map(app, settings!, migration);
app.MapModes(runtime, modes, migration, play);
app.MapState(runtime, options, games, modes, migration, play);
app.UseStaticFiles();
await app.RunAsync();

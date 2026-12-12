using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("GameServer").Get<GameServerOptions>()
    ?? throw new InvalidOperationException("GameServer configuration is required.");

var scopes = new GameScopeFactory(() =>
{
    new RegisterIoCDependencyExceptionHandler().Execute();
    Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log",
        (Func<object[], object>)(_ => (Action<string>)Console.WriteLine)).Execute();
});
var games = new ConfiguredGameFactory(scopes, Console.WriteLine);
Func<ICommand, Exception, ICommand> handler =
    (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);
var recovery = new ServerRecoveryBootstrap(options, games, scopes, handler);
var sessions = recovery.CreateSessions();
await using var runtime = new GameServerRuntime(options.WorkerCount, options.QueueCapacity,
    TimeSpan.FromMilliseconds(options.QuantumMilliseconds), sessions, scopes, handler);
var results = new ResultChannelRegistry(options.MaxResultConnections, options.ResultCapacity);
var tracking = new CommandResultTracking(results, handler, error => Console.Error.WriteLine(error));
var validator = new ConfiguredRequestValidator(options.Games);
var submissions = new CommandSubmissionService(validator,
    games.CreateCommandFactory(), runtime, tracking);
var migrationOptions = builder.Configuration.GetSection("Migration").Get<MigrationOptions>();
using var transport = migrationOptions is null ? null : new HttpMigrationTransport(migrationOptions);
var migration = migrationOptions is null ? null : new ServerMigrationService(migrationOptions, options, runtime,
    games, validator, submissions, transport!);
await using var app = ServerApplication.Build(builder, runtime, submissions, results,
    TimeSpan.FromMilliseconds(options.ResultSendTimeoutMilliseconds), () =>
    {
        migration?.EnsureSnapshotSafe();
        return recovery.SaveAfterStopAsync(runtime);
    }, migration, migrationOptions);
await app.RunAsync();

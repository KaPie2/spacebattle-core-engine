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
var games = new ConfiguredGameFactory(scopes, Console.WriteLine) { FollowHeading = options.FollowHeading };
Func<ICommand, Exception, ICommand> handler =
    (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);
var recovery = new ServerRecoveryBootstrap(options, games, scopes, handler);
var sessions = recovery.CreateSessions();
await using var runtime = new GameServerRuntime(options.WorkerCount, options.QueueCapacity,
    TimeSpan.FromMilliseconds(options.QuantumMilliseconds), sessions, scopes, handler, options.ExecutorsPerWorker,
    options.LateCommandCapacity);
var results = new ResultChannelRegistry(options.MaxResultConnections, options.ResultCapacity);
var tracking = new CommandResultTracking(results, handler, error => Console.Error.WriteLine(error));
var submissions = new CommandSubmissionService(new ConfiguredRequestValidator(options.Games),
    games.CreateCommandFactory(), runtime, tracking);
await using var app = ServerApplication.Build(builder, runtime, submissions, results,
    TimeSpan.FromMilliseconds(options.ResultSendTimeoutMilliseconds), () => recovery.SaveAfterStopAsync(runtime));
app.MapState(runtime, options, games);
app.UseStaticFiles();
await app.RunAsync();

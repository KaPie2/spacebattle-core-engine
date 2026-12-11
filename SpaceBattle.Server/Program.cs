using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("GameServer").Get<GameServerOptions>()
    ?? throw new InvalidOperationException("GameServer configuration is required.");
options.Validate();

var scopes = new GameScopeFactory(() =>
{
    new RegisterIoCDependencyExceptionHandler().Execute();
    Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log",
        (Func<object[], object>)(_ => (Action<string>)Console.WriteLine)).Execute();
});
var games = new ConfiguredGameFactory(scopes, Console.WriteLine);
var sessions = options.Games.Select(games.Create).ToArray();
await using var runtime = new GameServerRuntime(options.WorkerCount, options.QueueCapacity,
    TimeSpan.FromMilliseconds(options.QuantumMilliseconds), sessions, scopes,
    (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error));
var submissions = new CommandSubmissionService(new ConfiguredRequestValidator(options.Games),
    games.CreateCommandFactory(), runtime);
await using var app = ServerApplication.Build(builder, runtime, submissions);
await app.RunAsync();

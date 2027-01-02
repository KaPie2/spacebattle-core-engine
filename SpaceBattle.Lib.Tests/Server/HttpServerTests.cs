using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using App;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Lib.Tests.Server;

[Collection(IoCTestCollection.Name)]
public sealed partial class HttpServerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task HttpMove_ExecutesOnWorkerInTheCorrectGameScope(int workers)
    {
        await using var server = await RunningServer.Start(Options(workers));
        Assert.Equal(workers, server.Runtime.RunningWorkerCount);

        using var first = await server.Client.PostAsJsonAsync("/commands", Request("game-1", "first"));
        using var second = await server.Client.PostAsJsonAsync("/commands", Request("game-2", "second"));
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(new CommandAcceptedResponseDto(true, CommandId: "first"),
            await first.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>());

        var messages = new[] { await server.NextLog(), await server.NextLog() };
        Assert.Contains(messages, message => message.Contains("game=game-1") && message.Contains("position=[1,2]"));
        Assert.Contains(messages, message => message.Contains("game=game-2") && message.Contains("position=[12,11]"));
        await server.App.StopAsync();
        Assert.Equal(0, server.Runtime.RunningWorkerCount);
        Assert.Equal(new NVector(1, 2), server.ReadPosition("game-1"));
        Assert.Equal(new NVector(12, 11), server.ReadPosition("game-2"));
    }

    [Theory]
    [InlineData("missing", "Move", 0, "{\"objectId\":\"ship-1\"}", 404, SubmissionReasons.UnknownGame)]
    [InlineData("game-1", "ExecuteArbitraryCode", 0, "{}", 400, SubmissionReasons.UnknownCommand)]
    [InlineData("game-1", "Move", 0, "{}", 400, SubmissionReasons.InvalidArguments)]
    [InlineData("game-1", "Move", 0, "{\"objectId\":\"missing\"}", 400, SubmissionReasons.InvalidArguments)]
    [InlineData("game-1", "Move", 1, "{}", 409, SubmissionReasons.StaleGeneration)]
    [InlineData("game-1", "Move", -1, "{}", 400, "Generation must be non-negative.")]
    public async Task HttpRejectsInvalidRequestsWithoutChangingGame(string game, string command,
        long generation, string arguments, int status, string reason)
    {
        await using var server = await RunningServer.Start(Options());
        var request = new CommandRequestDto(game, command, JsonSerializer.Deserialize<JsonElement>(arguments), generation, "rejected");
        using var response = await server.Client.PostAsJsonAsync("/commands", request);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(new CommandAcceptedResponseDto(false, reason, "rejected"),
            await response.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>());
        await server.Runtime.StopAsync();
        Assert.Equal(new NVector(0, 0), server.ReadPosition("game-1"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    public async Task MalformedOrNullJson_ReturnsBadRequest(string json)
    {
        await using var server = await RunningServer.Start(Options());
        using var response = await server.Client.PostAsync("/commands", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task FullBacklogRejectsImmediately_AndShutdownDrainsAcceptedCommands()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = 0;
        var options = Options(1);
        options.QueueCapacity = 2;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.TrySetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException("Test did not release command.");
                Interlocked.Increment(ref executed);
            })
        });
        await using var server = await RunningServer.Start(options, factory);
        try
        {
            using var first = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            await entered.Task.WaitAsync(Timeout);
            using var second = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
            // Only one item is in inbox, but two are still pending. Limit covers game queues too.
            using var full = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
            Assert.Equal(SubmissionReasons.QueueFull,
                (await full.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>())!.Reason);

            var stopping = server.Runtime.StopAsync();
            Assert.False(stopping.IsCompleted);
            using var stopped = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, stopped.StatusCode);
            release.Set();
            await stopping.WaitAsync(Timeout);
            Assert.Equal(2, executed);
            Assert.Equal(0, server.Runtime.RunningWorkerCount);
            await server.App.StopAsync();
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task CommandErrorIsHandledInGameScope_AndCapacityIsReleased()
    {
        var options = Options(1);
        options.QueueCapacity = 1;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Fail"] = _ => new TestCommand(() => throw new InvalidOperationException("expected test failure")),
            ["Probe"] = _ => new TestCommand(() => Ioc.Resolve<Action<string>>("Logger.Log")("next command"))
        });
        await using var server = await RunningServer.Start(options, factory);
        using var failed = await server.Client.PostAsJsonAsync("/commands", Request(command: "Fail"));
        Assert.Equal(HttpStatusCode.Accepted, failed.StatusCode);
        Assert.Contains("expected test failure", await server.NextLog());
        // A log is emitted before PendingCommand releases its reservation. Retry only admission.
        using var deadline = new CancellationTokenSource(Timeout);
        while (true)
        {
            using var response = await server.Client.PostAsJsonAsync("/commands", Request(command: "Probe"), deadline.Token);
            if (response.StatusCode == HttpStatusCode.Accepted) break;
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            await Task.Delay(10, deadline.Token);
        }
        Assert.Equal("next command", await server.NextLog());
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public async Task ConfiguredExecutorsCanExecuteDifferentGamesConcurrently(int workers, int executors)
    {
        using var release = new ManualResetEventSlim();
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var threadIds = new ConcurrentDictionary<int, byte>();
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                threadIds.TryAdd(Environment.CurrentManagedThreadId, 0);
                if (threadIds.Count == 2) bothEntered.TrySetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException("Both workers did not execute.");
            })
        });
        var options = Options(workers);
        options.ExecutorsPerWorker = executors;
        await using var server = await RunningServer.Start(options, factory);
        try
        {
            using var first = await server.Client.PostAsJsonAsync("/commands", Request("game-1", command: "Block"));
            using var second = await server.Client.PostAsJsonAsync("/commands", Request("game-2", command: "Block"));
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
            await bothEntered.Task.WaitAsync(Timeout);
            Assert.Equal(2, threadIds.Count);
        }
        finally { release.Set(); }
    }

    [Fact]
    public void ConfigurationRejectsInvalidWorkersAndObjectDimensions()
    {
        var options = Options();
        options.LateCommandCapacity = 0;
        Assert.Throws<ArgumentException>(options.Validate);
        options.LateCommandCapacity = 1;
        options.WorkerCount = 0;
        Assert.Throws<ArgumentException>(options.Validate);
        options.WorkerCount = 1;
        options.Games[0].Objects[0].Velocity = [1];
        Assert.Throws<ArgumentException>(options.Validate);
        options = Options();
        options.Games[1].Id = options.Games[0].Id;
        Assert.Throws<ArgumentException>(options.Validate);
    }

    private static CommandRequestDto Request(string game = "game-1", string? id = null, string command = "Move") =>
        new(game, command, JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, id);

    private static GameServerOptions Options(int workers = 2) => new()
    {
        WorkerCount = workers,
        Games =
        [
            new() { Id = "game-1", Objects = [new() { Id = "ship-1", Position = [0, 0], Velocity = [1, 2] }] },
            new() { Id = "game-2", Objects = [new() { Id = "ship-1", Position = [10, 10], Velocity = [2, 1] }] }
        ]
    };

    private sealed class RunningServer : IAsyncDisposable
    {
        private readonly Channel<string> _logs = Channel.CreateUnbounded<string>();
        private readonly IGameScopeFactory _scopes;
        private readonly GameSession[] _sessions;
        private readonly HttpMigrationTransport? _transport;
        public ServerMigrationService? Migration { get; }
        public WebApplication App { get; }
        public GameServerRuntime Runtime { get; }
        public GameModeRegistry Modes { get; }
        public ResultChannelRegistry Results { get; }
        public HttpClient Client { get; } = new() { Timeout = Timeout };

        private RunningServer(GameServerOptions options, IGameCommandFactory? overrideFactory,
            Func<ICommand, Exception, ICommand>? overrideHandler, string? workerKey, bool balancing, MigrationOptions? migration)
        {
            Action<string> log = message => _logs.Writer.TryWrite(message);
            _scopes = new GameScopeFactory(() =>
            {
                new RegisterIoCDependencyExceptionHandler().Execute();
                Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log", (Func<object[], object>)(_ => log)).Execute();
            });
            var gameFactory = new ConfiguredGameFactory(_scopes, log) { FollowHeading = options.FollowHeading };
            Func<ICommand, Exception, ICommand> handler = overrideHandler ??
                ((command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error));
            var recovery = new ServerRecoveryBootstrap(options, gameFactory, _scopes, handler);
            _sessions = recovery.CreateSessions();
            Runtime = new GameServerRuntime(options.WorkerCount, options.QueueCapacity,
                TimeSpan.FromMilliseconds(options.QuantumMilliseconds), _sessions, _scopes, handler,
                options.ExecutorsPerWorker, options.LateCommandCapacity);
            Results = new ResultChannelRegistry(options.MaxResultConnections, options.ResultCapacity);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Configuration["WorkerControl:Key"] = workerKey;
            builder.Configuration["GameServer:Balancing:Enabled"] = balancing.ToString();
            builder.Configuration["GameServer:Balancing:IntervalMilliseconds"] = "20";
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var validator = new ConfiguredRequestValidator(options.Games);
            var submissions = new CommandSubmissionService(validator,
                overrideFactory ?? gameFactory.CreateCommandFactory(), Runtime,
                new CommandResultTracking(Results, handler, error => log(error.ToString())));
            var modes = Modes = new GameModeRegistry(options, gameFactory, submissions);
            gameFactory.OnGameFinished = (id, _) => modes.FinishGame(id);
            if (migration is not null)
            {
                _transport = new HttpMigrationTransport(migration, options.ServerId);
                Migration = new ServerMigrationService(migration, options, Runtime, gameFactory, validator, submissions, _transport, modes, Results);
            }
            App = ServerApplication.Build(builder, Runtime, submissions, Results,
                TimeSpan.FromMilliseconds(options.ResultSendTimeoutMilliseconds), () =>
                {
                    modes.StopAll();
                    return recovery.SaveAfterStopAsync(Runtime, modes);
                }, Migration);
            recovery.RestoreModes(modes, App.Lifetime);
            var play = migration is null ? null : MigrationEndpoints.Map(App, migration, Migration!);
            App.MapModes(Runtime, modes, Migration, play);
            App.MapState(Runtime, options, gameFactory, modes, Migration, play);
        }

        public static async Task<RunningServer> Start(GameServerOptions options, IGameCommandFactory? factory = null,
            Func<ICommand, Exception, ICommand>? handler = null, string? workerKey = null, bool balancing = false,
            MigrationOptions? migration = null, Action<WebApplication>? configure = null)
        {
            var server = new RunningServer(options, factory, handler, workerKey, balancing, migration);
            try
            {
                configure?.Invoke(server.App);
                await server.App.StartAsync();
                server.Client.BaseAddress = new Uri(server.App.Urls.Single());
                return server;
            }
            catch { await server.DisposeAsync(); throw; }
        }

        public async Task<string> NextLog() => await _logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

        public NVector ReadPosition(string gameId)
        {
            Assert.Equal(0, Runtime.RunningWorkerCount);
            NVector? position = null;
            _scopes.Execute(_sessions.Single(game => game.Id == gameId).Scope,
                new TestCommand(() => position = (NVector)Ioc.Resolve<IDictionary<string, object>>("Game.Object", "ship-1")["Position"]));
            return position!;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            _transport?.Dispose();
            try { await App.StopAsync().WaitAsync(Timeout); }
            finally
            {
                try { await Runtime.DisposeAsync(); }
                finally { await App.DisposeAsync(); }
            }
        }
    }

    private sealed class TestCommand(Action action) : ICommand
    {
        public void Execute() => action();
    }
}

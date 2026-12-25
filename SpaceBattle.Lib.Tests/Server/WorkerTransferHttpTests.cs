using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    private const string WorkerKey = "test-only-worker-control-secret-123456";
    private const string TransferPath = "/internal/games/game-1/transfer-worker";

    [Fact]
    public async Task HttpLateBufferFull_RejectsOnlyMovingGameAndKeepsQuotaForAnotherGame()
    {
        var options = Options();
        options.QueueCapacity = 3;
        options.LateCommandCapacity = 1;
        options.Games.Add(new() { Id = "game-3", Objects = [new() { Id = "ship-1", Position = [0], Velocity = [1] }] });
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.SetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException();
            }),
            ["Probe"] = request => new TestCommand(() => executed.Enqueue(request.CommandId!))
        });
        await using var server = await RunningServer.Start(options, factory);
        try
        {
            using var block = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.Accepted, block.StatusCode);
            await entered.Task.WaitAsync(Timeout);
            var transfer = server.Runtime.TransferAsync("game-1", "worker-2");
            using var late = await server.Client.PostAsJsonAsync("/commands", Request("game-1", "late", "Probe"));
            Assert.Equal(HttpStatusCode.Accepted, late.StatusCode);
            using var full = await server.Client.PostAsJsonAsync("/commands", Request("game-1", "rejected", "Probe"));
            Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
            Assert.Equal(SubmissionReasons.QueueFull,
                (await full.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>())!.Reason);
            using var other = await server.Client.PostAsJsonAsync("/commands", Request("game-3", "other", "Probe"));
            Assert.Equal(HttpStatusCode.Accepted, other.StatusCode);
            Assert.Equal(3, server.Runtime.Workers()[0].Pending);
            release.Set();
            Assert.Equal(TransferResult.Transferred, await transfer.WaitAsync(Timeout));
            await server.Runtime.StopAsync().WaitAsync(Timeout);
            Assert.Equal(new[] { "late", "other" }, executed.Order(StringComparer.Ordinal));
            Assert.All(server.Runtime.Workers(), worker => Assert.Equal(0, worker.Pending));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task AutoBalance_MovesWaitingGameWhileFirstExecutorRemainsBlocked_WithoutOperatorRequest()
    {
        var options = Options();
        options.Games.Add(new() { Id = "game-3", Objects = [new() { Id = "ship-1", Position = [0], Velocity = [1] }] });
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.SetResult(Environment.CurrentManagedThreadId);
                if (!release.Wait(Timeout)) throw new TimeoutException();
            }),
            ["Probe"] = _ => new TestCommand(() => executed.SetResult(Environment.CurrentManagedThreadId))
        });
        await using var server = await RunningServer.Start(options, commands, balancing: true);
        try
        {
            Assert.Contains(server.Runtime.Workers()[0].Games, game => game.GameId == "game-3");
            using var block = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.Accepted, block.StatusCode);
            var first = await entered.Task.WaitAsync(Timeout);
            using var probe = await server.Client.PostAsJsonAsync("/commands", Request("game-3", command: "Probe"));
            Assert.Equal(HttpStatusCode.Accepted, probe.StatusCode);
            Assert.NotEqual(first, await executed.Task.WaitAsync(Timeout));
            var workers = server.Runtime.Workers();
            Assert.Equal("game-1", Assert.Single(workers[0].Games).GameId);
            Assert.Equal(1, workers[0].BusyExecutors);
            Assert.Contains(workers[1].Games, game => game.GameId == "game-3");
        }
        finally { release.Set(); }
        await server.App.StopAsync().WaitAsync(Timeout);
        Assert.Equal(0, server.Runtime.RunningWorkerCount);
        Assert.All(server.Runtime.Workers(), worker => Assert.Equal(0, worker.Pending));
    }

    [Fact]
    public async Task HttpOnlyHost_ValidatesOperatorKeyBeforeStarting_AndTransfersWithoutWebSocket()
    {
        var scopes = new GameScopeFactory(() => { });
        await using var runtime = new GameServerRuntime(2, 4, Timeout,
            [new("game-1", scopes.Create())], scopes, (_, error) => throw error);
        var commands = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Probe"] = _ => new TestCommand(() => { })
        });
        var submissions = new CommandSubmissionService(new CommandRequestValidator(), commands, runtime);
        WebApplication Build(string key)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration["WorkerControl:Key"] = key;
            return ServerApplication.Build(builder, runtime, submissions);
        }

        Assert.Throws<ArgumentException>(() => Build("short"));
        Assert.Throws<ArgumentException>(() => Build(" "));
        Assert.Equal(0, runtime.RunningWorkerCount);
        await using var app = Build(WorkerKey);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = Timeout };
            client.DefaultRequestHeaders.Add("X-Worker-Key", WorkerKey);
            using var move = await client.PostAsJsonAsync(TransferPath, new WorkerTransferRequest("worker-2"));
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
            var probe = Request(id: "probe", command: "Probe");
            using var accepted = await client.PostAsJsonAsync("/commands", probe);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            using var noChannel = await client.PostAsJsonAsync("/commands", probe with { ResultChannelId = "missing" });
            Assert.Equal(HttpStatusCode.Conflict, noChannel.StatusCode);
        }
        finally { await app.StopAsync().WaitAsync(Timeout); }
        Assert.Equal(0, runtime.RunningWorkerCount);
    }

    [Fact]
    public async Task WorkerControl_IsOptIn_AndRequiresOperatorKey()
    {
        await using var disabled = await RunningServer.Start(Options());
        using var missing = await disabled.Client.GetAsync("/internal/workers");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await using var enabled = await RunningServer.Start(Options(), workerKey: WorkerKey);
        using var unauthenticated = await enabled.Client.GetAsync("/internal/workers");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        enabled.Client.DefaultRequestHeaders.Add("X-Worker-Key", "incorrect");
        using var denied = await enabled.Client.PostAsJsonAsync(TransferPath, new WorkerTransferRequest("worker-2"));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains(enabled.Runtime.Workers()[0].Games, game => game.GameId == "game-1");
    }

    [Fact]
    public async Task HttpTransfer_ChangesOwner_KeepsShipAndExistingResultChannel()
    {
        await using var server = await RunningServer.Start(Options(), workerKey: WorkerKey);
        var (socket, channel) = await ConnectResults(server);
        using (socket)
        {
            async Task Move(string commandId)
            {
                using var response = await server.Client.PostAsJsonAsync("/commands",
                    Request("game-1", commandId) with { ResultChannelId = channel });
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                var result = await ReadResult(socket);
                Assert.Equal(commandId, result.CommandId);
                Assert.Equal("succeeded", result.Status);
            }

            await Move("before");
            server.Client.DefaultRequestHeaders.Add("X-Worker-Key", WorkerKey);
            using var move = await server.Client.PostAsJsonAsync(TransferPath, new WorkerTransferRequest("worker-2"));
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
            Assert.Equal("Transferred", (await move.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            var workers = await server.Client.GetFromJsonAsync<WorkerStatus[]>("/internal/workers");
            Assert.Empty(workers![0].Games);
            Assert.Equal(2, workers[1].Games.Count);
            Assert.All(workers, worker => Assert.Equal(LifecyclePhase.Running, worker.Phase));
            await Move("after");
            await CloseResults(socket);
            await server.Runtime.StopAsync().WaitAsync(Timeout);
            var stopped = await server.Client.GetFromJsonAsync<WorkerStatus[]>("/internal/workers");
            Assert.All(stopped!, worker => Assert.Equal(LifecyclePhase.Stopped, worker.Phase));
            Assert.Equal(new NVector(2, 4), server.ReadPosition("game-1"));
            Assert.Equal(new NVector(10, 10), server.ReadPosition("game-2"));
        }
    }

    [Theory]
    [InlineData("", 400)]
    [InlineData("worker-99", 404)]
    [InlineData("worker-1", 200)]
    public async Task HttpInvalidOrRedundantTransfer_DoesNotChangeOwner(string target, int status)
    {
        await using var server = await RunningServer.Start(Options(), workerKey: WorkerKey);
        server.Client.DefaultRequestHeaders.Add("X-Worker-Key", WorkerKey);
        using var response = await server.Client.PostAsJsonAsync(TransferPath, new WorkerTransferRequest(target));
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Contains(server.Runtime.Workers()[0].Games, game => game.GameId == "game-1");
    }
}

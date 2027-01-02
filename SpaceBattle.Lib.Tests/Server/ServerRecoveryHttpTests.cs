using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public async Task Observation_ReadsLastPublishedStateDuringMutation_AndReportsFullPoolQuota()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var options = Options(1);
        options.ServerId = "alpha";
        options.QueueCapacity = 1;
        options.ExecutorsPerWorker = 2;
        await using var server = await RunningServer.Start(options);
        Assert.Throws<InvalidOperationException>(() => server.Runtime.StoppedRoutes());
        Assert.True(server.Runtime.TryGet("game-1", out var receiver));
        try
        {
            receiver.Receive(new TestCommand(() =>
            {
                var ship = App.Ioc.Resolve<Ship>("Game.Ship", "ship-1");
                ship.Position = new NVector(5, 6);
                entered.Set();
                if (!release.Wait(Timeout)) throw new TimeoutException();
            }));
            Assert.True(entered.Wait(Timeout));
            var workers = await server.Client.GetFromJsonAsync<JsonElement>("/workers");
            Assert.Equal("alpha", workers.GetProperty("serverId").GetString());
            Assert.Equal(1, workers.GetProperty("busyExecutors").GetInt32());
            Assert.Equal(1, workers.GetProperty("availableExecutors").GetInt32());
            Assert.Equal(1, workers.GetProperty("workers")[0].GetProperty("pending").GetInt32());
            var games = await server.Client.GetFromJsonAsync<JsonElement>("/games");
            Assert.Equal(2, games.GetArrayLength());
            Assert.False(games[1].GetProperty("accepting").GetBoolean());
            Assert.True(games[0].GetProperty("running").GetBoolean());
            var state = await server.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
            Assert.Equal(0, state.GetProperty("ships")[0].GetProperty("position")[0].GetInt32());
            using var missing = await server.Client.GetAsync("/games/missing/state");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally { release.Set(); }
        await server.Runtime.StopAsync().WaitAsync(Timeout);
        var final = await server.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
        Assert.Equal(5, final.GetProperty("ships")[0].GetProperty("position")[0].GetInt32());
        Assert.False(final.GetProperty("accepting").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryLimit_AbortsResults_ReportsFailure_AndPreservesPreviousSnapshot(bool stopDuringFailure)
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-{Guid.NewGuid():N}.json");
        const string previousSnapshot = "previous snapshot must survive failed shutdown";
        await File.WriteAllTextAsync(path, previousSnapshot);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int failures = 0;
        int completed = 0;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.TrySetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException();
            }),
            ["Crash"] = _ => new TestCommand(() =>
            {
                Interlocked.Increment(ref failures);
                throw new InvalidOperationException("worker failure");
            }),
            ["Probe"] = _ => new TestCommand(() => Interlocked.Increment(ref completed))
        });
        var options = Options(1);
        options.QueueCapacity = 8;
        options.SaveSnapshotPath = path;
        var server = await RunningServer.Start(options, factory,
            (_, _) => new TestCommand(() => throw new InvalidOperationException("broken handler")));
        try
        {
            var (socket, channel) = await ConnectResults(server);
            using (socket)
            {
                using var blocked = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
                Assert.Equal(HttpStatusCode.Accepted, blocked.StatusCode);
                await entered.Task.WaitAsync(Timeout);
                for (int index = 0; index < 4; index++)
                {
                    using var response = await server.Client.PostAsJsonAsync("/commands", Request(command: "Crash"));
                    Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                }
                using var pending = await server.Client.PostAsJsonAsync("/commands",
                    Request(id: "pending-result", command: "Probe") with { ResultChannelId = channel });
                Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
                var stopping = stopDuringFailure ? server.App.StopAsync() : null;
                release.Set();

                var failure = await server.Runtime.RecoveryFailure.WaitAsync(Timeout);
                Assert.Contains("recovery limit", failure.Message, StringComparison.OrdinalIgnoreCase);
                using var deadline = new CancellationTokenSource(Timeout);
                try
                {
                    var message = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[1024]), deadline.Token);
                    Assert.Equal(WebSocketMessageType.Close, message.MessageType);
                }
                catch (WebSocketException) { /* Terminal runtime failure aborts the connection. */ }
                var error = await Record.ExceptionAsync(() => (stopping ?? server.App.StopAsync()).WaitAsync(Timeout));
                Assert.NotNull(error);
                Assert.IsNotType<TimeoutException>(error);
                Assert.Equal(3, server.Runtime.RecoveredWorkerCount);
                Assert.Equal(4, failures);
                Assert.Equal(0, completed);
                Assert.Equal(0, server.Runtime.RunningWorkerCount);
                Assert.Throws<InvalidOperationException>(() => server.Results.Reserve(channel));
                Assert.Equal(previousSnapshot, await File.ReadAllTextAsync(path));
                Assert.True(server.Runtime.TryGet("game-1", out var receiver));
                Assert.Throws<InvalidOperationException>(() => receiver.Receive(new TestCommand(() => { })));
            }
        }
        finally
        {
            release.Set();
            try
            {
                // StopAsync intentionally remains faulted, including during disposal.
                var error = await Record.ExceptionAsync(async () => await server.DisposeAsync());
                Assert.IsNotType<TimeoutException>(error);
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public async Task HeadingSurvivesServerRestartBetweenTurns()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.FollowHeading = true;
            options.SaveSnapshotPath = path;
            var ship = options.Games[0].Objects[0];
            ship.Velocity = [5, 0];
            ship.Direction = [0, 8];
            ship.AngleVelocity = [-1, 8];
            await using (var first = await RunningServer.Start(options))
            {
                using var turn = await first.Client.PostAsJsonAsync("/commands", Request(command: "Rotate"));
                Assert.Equal(HttpStatusCode.Accepted, turn.StatusCode);
                await first.App.StopAsync().WaitAsync(Timeout);
            }

            var restart = Options();
            restart.RestoreSnapshotPath = path;
            await using var second = await RunningServer.Start(restart);
            using var next = await second.Client.PostAsJsonAsync("/commands", Request(command: "Rotate"));
            Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
            using var move = await second.Client.PostAsJsonAsync("/commands", Request());
            Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
            await second.App.StopAsync().WaitAsync(Timeout);
            Assert.Equal(new NVector(0, -5), second.ReadPosition("game-1"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task HttpServer_SavesAfterDrain_RestoresAndContinuesMovement()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.SaveSnapshotPath = path;
            options.ExecutorsPerWorker = 2;
            var ship = options.Games[0].Objects[0];
            ship.Direction = [3, 8];
            ship.AngleVelocity = [-2, 8];
            ship.FuelLevel = 42;
            ship.FuelConsumption = 3;
            await using (var first = await RunningServer.Start(options))
            {
                using var response = await first.Client.PostAsJsonAsync("/commands", Request(id: "before"));
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                await first.App.StopAsync().WaitAsync(Timeout);
                Assert.Equal(0, first.Runtime.RunningWorkerCount);
            }
            Assert.True(File.Exists(path));
            var restoredOptions = Options();
            restoredOptions.Games.Clear(); // Snapshot supplies the game configuration.
            restoredOptions.RestoreSnapshotPath = path;
            await using var restored = await RunningServer.Start(restoredOptions);
            var state = await restored.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
            Assert.Equal("worker-1", state.GetProperty("workerId").GetString());
            var saved = state.GetProperty("ships")[0].Deserialize<GameObjectSnapshotDto>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal(new[] { 1, 2 }, saved.Position);
            Assert.Equal(39, saved.FuelLevel);
            Assert.Equal(3, saved.FuelConsumption);
            Assert.Equal(3, saved.Direction);
            Assert.Equal(8, saved.AngleDenominator);
            Assert.Equal(-2, saved.AngularVelocity);
            using var next = await restored.Client.PostAsJsonAsync("/commands", Request(id: "after"));
            Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
            Assert.Contains("position=[2,4]", await restored.NextLog());
            await restored.App.StopAsync().WaitAsync(Timeout);
            Assert.Equal(new NVector(2, 4), restored.ReadPosition("game-1"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Restore_ExecutesPendingCommandsBeforeNewHttpCommands()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-{Guid.NewGuid():N}.json");
        try
        {
            var state = new GameStateSnapshotDto(
                [new GameObjectSnapshotDto("ship-1", [20, 30], [1, 2])], [Request(id: "pending")]);
            var snapshot = new ServerSnapshotDto(1, 0,
                [new GameSnapshotDto("game-1", 0, JsonSerializer.SerializeToElement(state, new JsonSerializerOptions(JsonSerializerDefaults.Web)))],
                new Dictionary<string, string> { ["game-1"] = "worker-2" });
            await File.WriteAllTextAsync(path, new JsonServerSnapshotSerializer().Serialize(snapshot));
            var options = Options();
            options.RestoreSnapshotPath = path;
            await using var server = await RunningServer.Start(options);
            Assert.Contains("position=[21,32]", await server.NextLog());
            using var response = await server.Client.PostAsJsonAsync("/commands", Request(id: "new"));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.Contains("position=[22,34]", await server.NextLog());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("worker-3", 1, 0, null)]
    [InlineData("worker-1", -1, 0, null)]
    [InlineData("worker-1", 1, 2, null)]
    [InlineData("worker-1", 1, 1, "old-channel")]
    public async Task Restore_RejectsInvalidRouteFuelBacklogOrChannel(string owner, int fuel, int count, string? channel)
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-{Guid.NewGuid():N}.json");
        try
        {
            var builder = new ServerSnapshotDocumentBuilder();
            builder.BeginServer(1, 0);
            builder.BeginGame("game-1", 0, owner);
            builder.AddObject(new("ship-1", [1], [1], FuelLevel: fuel));
            for (var i = 0; i < count; ++i)
                builder.AddPendingCommand(Request(id: i.ToString()) with { ResultChannelId = channel });
            builder.EndGame();
            builder.EndServer();
            await File.WriteAllTextAsync(path, builder.ToJson());
            var options = Options();
            options.QueueCapacity = 1;
            options.RestoreSnapshotPath = path;
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunningServer.Start(options));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task InvalidSnapshot_PreventsServerStartup()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, "{\"formatVersion\":999,\"generation\":0,\"games\":[],\"routes\":{}}");
            var options = Options();
            options.RestoreSnapshotPath = path;
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunningServer.Start(options));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FatalWorkerFailure_ReplacesThread_PreservesAcceptedBacklog_WithoutReplayingFailedCommand(bool stopDuringFailure)
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int failures = 0;
        int completed = 0;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.TrySetResult(Environment.CurrentManagedThreadId);
                if (!release.Wait(Timeout)) throw new TimeoutException();
            }),
            ["Crash"] = _ => new TestCommand(() =>
            {
                Interlocked.Increment(ref failures);
                throw new InvalidOperationException("fatal test failure");
            }),
            ["Probe"] = request => new TestCommand(() =>
            {
                Interlocked.Increment(ref completed);
                if (request.GameId == "game-1") resumed.TrySetResult(Environment.CurrentManagedThreadId);
            })
        });
        await using var server = await RunningServer.Start(Options(1), factory,
            (_, _) => new TestCommand(() => throw new InvalidOperationException("broken handler")));
        try
        {
            using var blocked = await server.Client.PostAsJsonAsync("/commands", Request(command: "Block"));
            Assert.Equal(HttpStatusCode.Accepted, blocked.StatusCode);
            int oldThread = await entered.Task.WaitAsync(Timeout);
            using var crash = await server.Client.PostAsJsonAsync("/commands", Request(command: "Crash"));
            Assert.Equal(HttpStatusCode.Accepted, crash.StatusCode);
            using var pending = await server.Client.PostAsJsonAsync("/commands", Request(command: "Probe"));
            using var otherGame = await server.Client.PostAsJsonAsync("/commands", Request("game-2", command: "Probe"));
            Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, otherGame.StatusCode);
            var stopping = stopDuringFailure ? server.Runtime.StopAsync() : null;
            release.Set();
            Assert.NotEqual(oldThread, await resumed.Task.WaitAsync(Timeout));
            await (stopping ?? server.Runtime.StopAsync()).WaitAsync(Timeout);
            Assert.Equal(1, server.Runtime.RecoveredWorkerCount);
            Assert.Equal(1, failures);
            Assert.Equal(2, completed);
            Assert.Equal(0, server.Runtime.RunningWorkerCount);
        }
        finally { release.Set(); }
    }
}

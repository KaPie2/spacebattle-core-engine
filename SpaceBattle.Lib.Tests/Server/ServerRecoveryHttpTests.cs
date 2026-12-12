using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public async Task EmptyServer_CanStartSaveAndRestoreAfterExportingAllGames()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spacebattle-empty-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.Games.Clear();
            options.SaveSnapshotPath = path;
            await using (var server = await RunningServer.Start(options))
            {
                Assert.Equal(2, server.Runtime.RunningWorkerCount);
                await server.App.StopAsync().WaitAsync(Timeout);
            }
            var restored = Options();
            restored.RestoreSnapshotPath = path;
            await using var empty = await RunningServer.Start(restored);
            using var response = await empty.Client.PostAsJsonAsync("/commands", Request());
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
            ["Probe"] = _ => new TestCommand(() =>
            {
                Interlocked.Increment(ref completed);
                resumed.TrySetResult(Environment.CurrentManagedThreadId);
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

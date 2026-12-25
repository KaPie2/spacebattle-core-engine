using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public async Task TransferRecovery_RestoresShipAndActualOwner_AndContinuesMoveAndRotate()
    {
        var path = Path.Combine(Path.GetTempPath(), $"transfer-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.SaveSnapshotPath = path;
            var ship = options.Games[0].Objects[0];
            ship.Direction = [1, 8];
            ship.AngleVelocity = [2, 8];
            ship.FuelLevel = 100;
            ship.FuelConsumption = 10;
            await using (var first = await RunningServer.Start(options))
            {
                await ExecuteAndObserve(first, "Move", "fuel=90");
                Assert.Equal(TransferResult.Transferred,
                    await first.Runtime.TransferAsync("game-1", "worker-2").WaitAsync(Timeout));
                await ExecuteAndObserve(first, "Rotate", "angle=[3,8]");
                await first.App.StopAsync().WaitAsync(Timeout);
            }

            var restore = Options();
            restore.RestoreSnapshotPath = path;
            await using var second = await RunningServer.Start(restore);
            await CheckShip(second, [1, 2], 90, 3);
            await ExecuteAndObserve(second, "Move", "fuel=80");
            await ExecuteAndObserve(second, "Rotate", "angle=[5,8]");
            await second.Runtime.StopAsync().WaitAsync(Timeout);
            await CheckShip(second, [2, 4], 80, 5);
        }
        finally { File.Delete(path); }
    }

    private static async Task ExecuteAndObserve(RunningServer server, string command, string expected)
    {
        using var response = await server.Client.PostAsJsonAsync("/commands", Request(id: command, command: command));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Contains(expected, await server.NextLog());
    }

    private static async Task CheckShip(RunningServer server, int[] position, int fuel, int direction)
    {
        var view = await server.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
        Assert.Equal("worker-2", view.GetProperty("workerId").GetString());
        var ship = view.GetProperty("ships")[0];
        Assert.Equal(position, ship.GetProperty("position").Deserialize<int[]>());
        Assert.Equal(fuel, ship.GetProperty("fuelLevel").GetInt32());
        Assert.Equal(direction, ship.GetProperty("direction").GetInt32());
        Assert.Equal(8, ship.GetProperty("angleDenominator").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferRecovery_CrashDuringTransfer_DrainsLateCommandsOnceInOrder(bool crashSource)
    {
        var options = Options();
        options.ExecutorsPerWorker = 2;
        options.Games.Add(new() { Id = "game-3" });
        await using var server = await RunningServer.Start(options, handler: (_, error) => throw error);
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var runtime = server.Runtime;
        Assert.True(runtime.TryGet("game-1", out var address));
        Assert.True(runtime.TryGet(crashSource ? "game-3" : "game-2", out var crash));
        var seen = new System.Collections.Concurrent.ConcurrentQueue<int>();
        try
        {
            address.Receive(new TestCommand(() =>
            {
                entered.Set();
                if (!release.Wait(Timeout)) throw new TimeoutException();
                seen.Enqueue(1);
            }));
            Assert.True(entered.Wait(Timeout));
            var transfer = runtime.TransferAsync("game-1", "worker-2");
            address.Receive(new TestCommand(() => seen.Enqueue(2)));
            address.Receive(new TestCommand(() => seen.Enqueue(3)));
            crash.Receive(new TestCommand(() => throw new InvalidOperationException("fatal")));
            Assert.True(SpinWait.SpinUntil(() => runtime.Observe().Any(w => w.Faulted || w.Generation == 1), Timeout));
            if (crashSource) Assert.Equal(0, runtime.RecoveredWorkerCount);
            release.Set();
            Assert.Equal(TransferResult.Stopped, await transfer.WaitAsync(Timeout));
            Assert.True(SpinWait.SpinUntil(() => runtime.RecoveredWorkerCount == 1, Timeout));
            await runtime.StopAsync().WaitAsync(Timeout);
            Assert.Equal(new[] { 1, 2, 3 }, seen.ToArray());
            Assert.Equal("worker-1", runtime.StoppedRoutes()["game-1"]);
            Assert.All(runtime.Workers(), worker => Assert.Equal(0, worker.Pending));
        }
        finally { release.Set(); }
    }

    [Theory]
    [InlineData("game-1", "worker-2")]
    [InlineData("game-3", "worker-1")]
    public async Task TransferRecovery_FailureOfEitherWorker_PreservesProxyAndOwner(string crashGame, string failed)
    {
        var options = Options();
        options.Games.Add(new() { Id = "game-3" });
        await using var server = await RunningServer.Start(options, handler: (_, error) => throw error);
        var runtime = server.Runtime;
        Assert.True(runtime.TryGet("game-1", out var original));
        Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("game-1", "worker-2").WaitAsync(Timeout));
        Assert.True(runtime.TryGet(crashGame, out var address));
        address.Receive(new TestCommand(() => throw new InvalidOperationException("fatal")));
        Assert.True(SpinWait.SpinUntil(() => runtime.RecoveredWorkerCount == 1, Timeout));
        Assert.Equal(1, runtime.Observe().Single(w => w.WorkerId == failed).Generation);
        var owner = Assert.Single(runtime.Workers(), w => w.Games.Any(g => g.GameId == "game-1"));
        Assert.Equal("worker-2", owner.WorkerId);
        var count = 0;
        original.Receive(new TestCommand(() => Interlocked.Increment(ref count)));
        Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("game-1", "worker-1").WaitAsync(Timeout));
        await runtime.StopAsync().WaitAsync(Timeout);
        Assert.Equal(1, count);
        Assert.Equal("worker-1", runtime.StoppedRoutes()["game-1"]);
    }
}

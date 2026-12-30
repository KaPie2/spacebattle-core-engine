using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public sealed class WorkerLifecycleTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private sealed class Command(Action action) : ICommand { public void Execute() => action(); }

    private static GameServerRuntime Create(int workers = 1, int executors = 1)
    {
        var scopes = new GameScopeFactory(() => { });
        return new GameServerRuntime(workers, 8, TimeSpan.FromTicks(1),
            [new("A", scopes.Create()), new("B", scopes.Create())], scopes, (_, error) => throw error, executors, maxWorkerReplacements: 0);
    }

    private static ICommandReceiver Address(GameServerRuntime server, string game)
    {
        Assert.True(server.TryGet(game, out var address));
        return address;
    }

    private static async Task AssertClosed(GameServerRuntime server)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Address(server, "A").Receive(new Command(() => { })));
        Assert.Equal(SubmissionReasons.ServerStopped, error.Message);
        Assert.Equal(TransferResult.Stopped, await server.TransferAsync("A", "worker-2"));
        Assert.False(await server.TryBalanceAsync(new("A", "worker-1", "worker-2")));
    }

    private static void HoldA(GameServerRuntime runtime, ManualResetEventSlim release)
    {
        using var entered = new ManualResetEventSlim();
        Address(runtime, "A").Receive(new Command(() =>
        {
            entered.Set();
            if (!release.Wait(Limit)) throw new TimeoutException();
        }));
        Assert.True(entered.Wait(Limit));
    }

    [Fact]
    public async Task StopBeforeStart_IsTerminalAndDoesNotJoinUnstartedThreads()
    {
        await using var server = Create(2);
        Assert.Equal(LifecyclePhase.Created, server.Phase);
        Assert.All(server.Workers(), worker => Assert.Equal(LifecyclePhase.Created, worker.Phase));
        Assert.Equal(0, server.RunningWorkerCount);
        await AssertClosed(server);
        var stop = server.StopAsync();
        await stop.WaitAsync(Limit);
        Assert.Same(stop, server.StopAsync());
        Assert.Equal(LifecyclePhase.Stopped, server.Phase);
        Assert.All(server.Workers(), worker => Assert.Equal(LifecyclePhase.Stopped, worker.Phase));
        Assert.Throws<InvalidOperationException>(server.Start);
        await AssertClosed(server);
    }

    [Fact]
    public async Task ConcurrentStopSharesOneDrain_RejectsRestartAndFinishesAcceptedWork()
    {
        await using var server = Create();
        server.Start();
        server.Start();
        Assert.Equal(LifecyclePhase.Running, server.Phase);
        Assert.Equal(LifecyclePhase.Running, Assert.Single(server.Workers()).Phase);
        Assert.Equal(1, server.RunningWorkerCount);
        using var release = new ManualResetEventSlim();
        int count = 0;
        try
        {
            HoldA(server, release);
            Address(server, "A").Receive(new Command(() => Interlocked.Increment(ref count)));
            var stops = new Task[8];
            Parallel.For(0, stops.Length, index => { stops[index] = server.StopAsync(); });
            Assert.All(stops, stop => Assert.Same(stops[0], stop));
            Assert.False(stops[0].IsCompleted);
            Assert.Equal(LifecyclePhase.Stopping, server.Phase);
            var worker = Assert.Single(server.Workers());
            Assert.Equal(LifecyclePhase.Stopping, worker.Phase);
            Assert.Contains(worker.Games, game => game.GameId == "A" && game.Running);
            Assert.Throws<InvalidOperationException>(server.Start);
            await AssertClosed(server);
            release.Set();
            await stops[0].WaitAsync(Limit);
            Assert.Equal(1, count);
            Assert.Equal(LifecyclePhase.Stopped, server.Phase);
            Assert.Equal(LifecyclePhase.Stopped, Assert.Single(server.Workers()).Phase);
            Assert.Throws<InvalidOperationException>(server.Start);
            await AssertClosed(server);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task FaultBeforeStop_ClosesAdmissionImmediately_ButWaitsForAnotherLiveExecutor()
    {
        var server = Create(executors: 2);
        using var release = new ManualResetEventSlim();
        server.Start();
        try
        {
            HoldA(server, release);
            Address(server, "B").Receive(new Command(() => throw new InvalidOperationException("fatal B")));
            Assert.True(SpinWait.SpinUntil(() => server.Phase == LifecyclePhase.Faulted, Limit));
            Assert.Equal(0, server.RunningWorkerCount);
            var failed = Assert.Single(server.Workers());
            Assert.Equal(LifecyclePhase.Faulted, failed.Phase);
            Assert.Contains(failed.Games, game => game.GameId == "A" && game.Running);
            Assert.Throws<InvalidOperationException>(server.Start);
            await AssertClosed(server);
            var stop = server.StopAsync();
            Assert.False(stop.IsCompleted);
            release.Set();
            var error = await Assert.ThrowsAsync<AggregateException>(() => stop.WaitAsync(Limit));
            Assert.Contains("fatal B", error.ToString());
            Assert.Same(stop, server.StopAsync());
            Assert.Throws<InvalidOperationException>(server.Start);
            Assert.Equal(LifecyclePhase.Faulted, server.Phase);
            var joined = Assert.Single(server.Workers());
            Assert.Equal(LifecyclePhase.Faulted, joined.Phase);
            Assert.Equal(0, joined.BusyExecutors);
            Assert.All(joined.Games, game => Assert.False(game.Running));
        }
        finally
        {
            release.Set();
            await Assert.ThrowsAsync<AggregateException>(() => server.DisposeAsync().AsTask().WaitAsync(Limit));
        }
    }

    [Fact]
    public async Task FatalCommand_DrainsUnaffectedWorkerWithoutReopeningAdmission()
    {
        var server = Create(workers: 2);
        using var release = new ManualResetEventSlim();
        server.Start();
        int executed = 0;
        try
        {
            HoldA(server, release);
            Address(server, "A").Receive(new Command(() => Interlocked.Increment(ref executed)));
            Address(server, "B").Receive(new Command(() => throw new InvalidOperationException("fatal B")));
            Assert.True(SpinWait.SpinUntil(() => server.Phase == LifecyclePhase.Faulted, Limit));
            Assert.Equal(LifecyclePhase.Stopping, server.Workers()[0].Phase);
            await AssertClosed(server);
            release.Set();
            await Assert.ThrowsAsync<AggregateException>(() => server.StopAsync().WaitAsync(Limit));
            Assert.Equal(1, executed);
            var workers = server.Workers();
            Assert.Equal(LifecyclePhase.Stopped, workers[0].Phase);
            Assert.Equal(0, workers[0].Pending);
            Assert.Equal(LifecyclePhase.Faulted, workers[1].Phase);
        }
        finally
        {
            release.Set();
            await Assert.ThrowsAsync<AggregateException>(() => server.DisposeAsync().AsTask().WaitAsync(Limit));
        }
    }

    [Fact]
    public async Task TargetFailureDuringTransfer_ShutdownDoesNotWaitForeverForStrandedLateCommand()
    {
        var server = Create(workers: 2);
        using var release = new ManualResetEventSlim();
        server.Start();
        int executed = 0;
        try
        {
            HoldA(server, release);
            var move = server.TransferAsync("A", "worker-2");
            Address(server, "A").Receive(new Command(() => Interlocked.Increment(ref executed)));
            Address(server, "B").Receive(new Command(() => throw new InvalidOperationException("failed target")));
            Assert.Equal(TransferResult.Stopped, await move.WaitAsync(Limit));
            var stop = server.StopAsync();
            Assert.False(stop.IsCompleted);
            release.Set();
            await Assert.ThrowsAsync<AggregateException>(() => stop.WaitAsync(Limit));
            var workers = server.Workers();
            Assert.Equal(LifecyclePhase.Faulted, workers[0].Phase);
            Assert.Equal(LifecyclePhase.Faulted, workers[1].Phase);
            var game = Assert.Single(workers[0].Games);
            Assert.Equal("A", game.GameId);
            Assert.False(game.Transferring);
            Assert.Equal(1, game.Pending);
            Assert.Equal(0, executed);
            Assert.Equal(0, server.RunningWorkerCount);
        }
        finally
        {
            release.Set();
            await Assert.ThrowsAsync<AggregateException>(() => server.DisposeAsync().AsTask().WaitAsync(Limit));
        }
    }
}

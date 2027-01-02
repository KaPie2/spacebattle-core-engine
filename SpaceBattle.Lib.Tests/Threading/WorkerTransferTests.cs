using System.Collections.Concurrent;
using App;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public sealed class WorkerTransferTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private sealed class Command(Action action) : ICommand { public void Execute() => action(); }

    private static GameServerRuntime Create(int capacity = 32, int executors = 2,
        int lateCommandCapacity = GameServerRuntime.DefaultLateCommandCapacity)
    {
        var scopes = new GameScopeFactory(() => { });
        var runtime = new GameServerRuntime(2, capacity, TimeSpan.FromTicks(1),
            [new("A", scopes.Create()), new("B", scopes.Create()), new("C", scopes.Create())],
            scopes, (_, error) => throw error, executors, lateCommandCapacity);
        runtime.Start();
        return runtime;
    }

    private static ICommandReceiver Address(GameServerRuntime runtime, string id)
    {
        Assert.True(runtime.TryGet(id, out var address));
        return address;
    }

    private static WorkerStatus Owner(GameServerRuntime runtime, string id) =>
        Assert.Single(runtime.Workers(), worker => worker.Games.Any(game => game.GameId == id));

    [Fact]
    public async Task StoppedRoutes_RestoreTheOwnerAfterTransfer()
    {
        await using var first = Create();
        Assert.Throws<InvalidOperationException>(() => first.StoppedRoutes());
        Assert.Equal(TransferResult.Transferred, await first.TransferAsync("A", "worker-2").WaitAsync(Limit));
        await first.StopAsync().WaitAsync(Limit);
        var routes = first.StoppedRoutes();
        Assert.Equal("worker-2", routes["A"]);
        var scopes = new GameScopeFactory(() => { });
        GameServerRuntime Restore(string owner) => new(2, 4, TimeSpan.FromTicks(1),
            [new("A", scopes.Create()) { WorkerId = owner }], scopes, (_, error) => throw error);
        Assert.Throws<ArgumentException>(() => Restore("worker-3"));
        await using var neverStarted = Restore(routes["A"]);
        await neverStarted.StopAsync().WaitAsync(Limit);
        Assert.Throws<InvalidOperationException>(() => neverStarted.StoppedRoutes());
        await using var second = Restore(routes["A"]);
        second.Start();
        Assert.Equal("worker-2", Owner(second, "A").WorkerId);
    }

    [Fact]
    public async Task Balance_RechecksLeaseTargetManualMoveAndShutdownAfterSampling()
    {
        await using var runtime = Create(executors: 1);
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        var move = new WorkerMove("C", "worker-1", "worker-2");
        Assert.False(await runtime.TryBalanceAsync(move));
        try
        {
            Address(runtime, "A").Receive(new Command(() =>
            {
                entered.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
            }));
            Assert.True(entered.Wait(Limit));
            Assert.False(await runtime.TryBalanceAsync(move));
            Assert.False(await runtime.TryBalanceAsync(move with { GameId = "missing" }));
            Assert.False(await runtime.TryBalanceAsync(move with { GameId = "A" }).WaitAsync(Limit));
            Address(runtime, "C").Receive(new Command(() => { }));
            Assert.Equal(move, new SpareExecutorStrategy().Select(runtime.Workers()));
            Assert.False(await runtime.TryBalanceAsync(move with { Target = "missing" }));
            Assert.False(await runtime.TryBalanceAsync(move with { Target = "worker-1" }));
            Address(runtime, "B").Receive(new Command(() =>
            {
                second.Set();
                if (!releaseSecond.Wait(Limit)) throw new TimeoutException();
            }));
            Assert.True(second.Wait(Limit));
            Assert.False(await runtime.TryBalanceAsync(move));
            Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("C", "worker-2").WaitAsync(Limit));
            Assert.False(await runtime.TryBalanceAsync(move));
            var manual = runtime.TransferAsync("A", "worker-2");
            Assert.False(await runtime.TryBalanceAsync(move with { GameId = "A" }));
            release.Set();
            Assert.Equal(TransferResult.Transferred, await manual.WaitAsync(Limit));
        }
        finally
        {
            release.Set();
            releaseSecond.Set();
        }
        await runtime.StopAsync().WaitAsync(Limit);
        Assert.False(await runtime.TryBalanceAsync(move));
    }

    [Fact]
    public async Task Balance_WithTwoExecutors_RechecksRemainingQuotaAndTransfersWhenRoomOpens()
    {
        var scopes = new GameScopeFactory(() => { });
        await using var runtime = new GameServerRuntime(2, 4, TimeSpan.FromTicks(1),
            [new("A", scopes.Create()),
                new("B", scopes.Create()),
                new("C", scopes.Create()),
                new("D", scopes.Create()),
                new("E", scopes.Create())], scopes, (_, error) => throw error, 2);
        runtime.Start();
        using var release = new ManualResetEventSlim();
        using var releaseTarget = new ManualResetEventSlim();
        using var started = new CountdownEvent(3);
        using var delivered = new CountdownEvent(2);
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            foreach (var id in new[] { "A", "B", "C" })
                Address(runtime, id).Receive(new Command(() =>
                {
                    started.Signal();
                    if (!(id == "B" ? releaseTarget : release).Wait(Limit)) throw new TimeoutException();
                }));
            Assert.True(started.Wait(Limit));
            var waiting = Address(runtime, "E");
            waiting.Receive(new Command(() => delivered.Signal()));
            waiting.Receive(new Command(() => delivered.Signal()));
            var move = new WorkerMove("E", "worker-1", "worker-2");
            Assert.Equal(move, new SpareExecutorStrategy().Select(runtime.Workers()));
            Address(runtime, "B").Receive(new Command(() => { }));
            Address(runtime, "B").Receive(new Command(() => drained.SetResult()));
            Assert.False(await runtime.TryBalanceAsync(move));
            Assert.Equal("worker-1", Owner(runtime, "E").WorkerId);
            releaseTarget.Set();
            await drained.Task.WaitAsync(Limit);
            Assert.True(await runtime.TryBalanceAsync(move).WaitAsync(Limit));
            Assert.True(delivered.Wait(Limit));
            Assert.Equal("worker-2", Owner(runtime, "E").WorkerId);
        }
        finally
        {
            release.Set();
            releaseTarget.Set();
        }
    }

    [Fact]
    public async Task RunningGame_ReturnsLeaseBeforeMoving_AndKeepsScopeOrderAndOldAddress()
    {
        await using var runtime = Create();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var unrelated = new ManualResetEventSlim();
        var events = new ConcurrentQueue<(int Index, int Thread, object Scope)>();
        void Record(int i) => events.Enqueue((i, Environment.CurrentManagedThreadId, Ioc.Resolve<object>("IoC.Scope.Current")));
        var a = Address(runtime, "A");
        try
        {
            a.Receive(new Command(() =>
            {
                entered.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
                Record(0);
            }));
            Assert.True(entered.Wait(Limit));
            a.Receive(new Command(() => Record(1)));
            var moving = runtime.TransferAsync("A", "worker-2");
            a.Receive(new Command(() => Record(2)));
            Assert.Equal(TransferResult.InProgress, await runtime.TransferAsync("A", "worker-2"));
            Address(runtime, "C").Receive(new Command(unrelated.Set));
            Assert.True(unrelated.Wait(Limit));
            Assert.False(moving.IsCompleted);
            Assert.Empty(events);
            Assert.Equal("worker-1", Owner(runtime, "A").WorkerId);
            Assert.True(Owner(runtime, "A").Games.Single(g => g.GameId == "A").Transferring);
            release.Set();
            Assert.Equal(TransferResult.Transferred, await moving.WaitAsync(Limit));
            Assert.Equal("worker-2", Owner(runtime, "A").WorkerId);
            a.Receive(new Command(() => Record(3)));
            await runtime.StopAsync().WaitAsync(Limit);
            Assert.Equal(new[] { 0, 1, 2, 3 }, events.Select(e => e.Index));
            Assert.All(events.Skip(1), e => Assert.NotEqual(events.First().Thread, e.Thread));
            Assert.All(events, e => Assert.Same(events.First().Scope, e.Scope));
            Assert.All(runtime.Workers(), worker => Assert.Equal(0, worker.Pending));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task FullTarget_RestoresSourceAndLateQueue_ThenAllowsRetryAndReturn()
    {
        await using var runtime = Create(2);
        using var entered = new CountdownEvent(2);
        using var releaseA = new ManualResetEventSlim();
        using var releaseB = new ManualResetEventSlim();
        using var delivered = new ManualResetEventSlim();
        var a = Address(runtime, "A");
        var b = Address(runtime, "B");
        ICommand Block(ManualResetEventSlim signal) => new Command(() =>
        {
            entered.Signal();
            if (!signal.Wait(Limit)) throw new TimeoutException();
        });
        try
        {
            a.Receive(Block(releaseA));
            b.Receive(Block(releaseB));
            Assert.True(entered.Wait(Limit));
            b.Receive(new Command(() => { }));
            var moving = runtime.TransferAsync("A", "worker-2");
            a.Receive(new Command(delivered.Set));
            Assert.Equal(SubmissionReasons.QueueFull,
                Assert.Throws<InvalidOperationException>(() => a.Receive(new Command(() => { }))).Message);
            releaseA.Set();
            Assert.Equal(TransferResult.TargetFull, await moving.WaitAsync(Limit));
            Assert.True(delivered.Wait(Limit));
            Assert.Equal("worker-1", Owner(runtime, "A").WorkerId);
            releaseB.Set();
            Assert.True(SpinWait.SpinUntil(() => runtime.Workers().All(w => w.Pending == 0), Limit));
            Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("A", "worker-2").WaitAsync(Limit));
            Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("A", "worker-1").WaitAsync(Limit));
            Assert.Equal("worker-1", Owner(runtime, "A").WorkerId);
        }
        finally { releaseA.Set(); releaseB.Set(); }
    }

    [Fact]
    public async Task WaitingGame_MovesWithItsBacklog_AndReleasesSourceQuota()
    {
        await using var runtime = Create(3, 1);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var startedOnTarget = new ManualResetEventSlim();
        var a = Address(runtime, "A");
        var c = Address(runtime, "C");
        try
        {
            c.Receive(new Command(() =>
            {
                entered.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
            }));
            Assert.True(entered.Wait(Limit));
            a.Receive(new Command(() =>
            {
                startedOnTarget.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
            }));
            a.Receive(new Command(() => { }));
            Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("A", "worker-2").WaitAsync(Limit));
            Assert.True(startedOnTarget.Wait(Limit));
            Assert.Equal(1, Owner(runtime, "C").Pending);
            Assert.Equal(2, Owner(runtime, "A").Pending);
            Assert.Equal(1, Owner(runtime, "A").BusyExecutors);
            a.Receive(new Command(() => { }));
            Assert.Throws<InvalidOperationException>(() => a.Receive(new Command(() => { })));
            c.Receive(new Command(() => { }));
            c.Receive(new Command(() => { }));
        }
        finally { release.Set(); }
        await runtime.StopAsync().WaitAsync(Limit);
        Assert.All(runtime.Workers(), worker => Assert.Equal(0, worker.Pending));
    }

    [Fact]
    public async Task OppositeTransfers_DoNotWaitOnEachOther_AndKeepEveryAcceptedCommand()
    {
        await using var runtime = Create(512);
        var a = Address(runtime, "A");
        var b = Address(runtime, "B");
        var first = new ConcurrentQueue<int>();
        var second = new ConcurrentQueue<int>();
        for (int i = 0; i < 40; i++)
        {
            var n = i;
            var moveA = runtime.TransferAsync("A", i % 2 == 0 ? "worker-2" : "worker-1");
            var moveB = runtime.TransferAsync("B", i % 2 == 0 ? "worker-1" : "worker-2");
            a.Receive(new Command(() => first.Enqueue(n)));
            b.Receive(new Command(() => second.Enqueue(n)));
            Assert.All(await Task.WhenAll(moveA, moveB).WaitAsync(Limit),
                result => Assert.Equal(TransferResult.Transferred, result));
        }
        await runtime.StopAsync().WaitAsync(Limit);
        Assert.Equal(Enumerable.Range(0, 40), first);
        Assert.Equal(Enumerable.Range(0, 40), second);
    }

    [Fact]
    public async Task Stop_ClosesAdmissionButWaitsForOutstandingTransferAndCommands()
    {
        await using var runtime = Create();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var count = 0;
        var a = Address(runtime, "A");
        try
        {
            a.Receive(new Command(() =>
            {
                entered.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
            }));
            Assert.True(entered.Wait(Limit));
            var transfer = runtime.TransferAsync("A", "worker-2");
            a.Receive(new Command(() => count++));
            var stop = runtime.StopAsync();
            Assert.False(stop.IsCompleted);
            Assert.Equal(TransferResult.Stopped, await runtime.TransferAsync("B", "worker-1"));
            Assert.Throws<InvalidOperationException>(() => a.Receive(new Command(() => count++)));
            release.Set();
            Assert.Equal(TransferResult.Transferred, await transfer.WaitAsync(Limit));
            await stop.WaitAsync(Limit);
            Assert.Equal(1, count);
            Assert.Equal(0, runtime.RunningWorkerCount);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task MoreThanOneIntakeBatch_PreservesTheBoundaryBetweenQueuedAndLateCommands()
    {
        await using var runtime = Create(256, 1, lateCommandCapacity: 127);
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var records = new ConcurrentQueue<(int Index, int Thread)>();
        int originalThread = 0;
        var a = Address(runtime, "A");
        void Submit(int index) => a.Receive(new Command(() => records.Enqueue((index, Environment.CurrentManagedThreadId))));
        try
        {
            a.Receive(new Command(() =>
            {
                originalThread = Environment.CurrentManagedThreadId;
                entered.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
            }));
            Assert.True(entered.Wait(Limit));
            for (int i = 0; i < 128; i++) Submit(i);
            var transfer = runtime.TransferAsync("A", "worker-2");
            for (int i = 128; i < 255; i++) Submit(i);
            release.Set();
            Assert.Equal(TransferResult.Transferred, await transfer.WaitAsync(Limit));
            await runtime.StopAsync().WaitAsync(Limit);
            Assert.Equal(Enumerable.Range(0, 255), records.Select(r => r.Index));
            Assert.All(records, record => Assert.NotEqual(originalThread, record.Thread));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task FatalQuantum_RejectsOutstandingTransferWithoutPublishingDestination()
    {
        var runtime = Create();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            Address(runtime, "A").Receive(new Command(() =>
            {
                entered.Set();
                if (!release.Wait(Limit)) throw new TimeoutException();
                throw new InvalidOperationException("Fatal command and handler.");
            }));
            Assert.True(entered.Wait(Limit));
            var transfer = runtime.TransferAsync("A", "worker-2");
            var stop = runtime.StopAsync();
            release.Set();
            Assert.Equal(TransferResult.Stopped, await transfer.WaitAsync(Limit));
            await Assert.ThrowsAsync<AggregateException>(() => stop.WaitAsync(Limit));
            Assert.Equal("worker-1", Owner(runtime, "A").WorkerId);
        }
        finally
        {
            release.Set();
            try { await runtime.DisposeAsync(); }
            catch (AggregateException) { }
        }
    }

    [Fact]
    public void AmbiguousOrIncompleteGameAssignments_AreRejectedBeforeStartingWorkers()
    {
        var scopes = new GameScopeFactory(() => { });
        var a = new GameSession("A", scopes.Create());
        GameServerRuntime Build(GameSession second) => new(2, 1, Limit, [a, second], scopes, (_, error) => throw error);
        Assert.Throws<ArgumentException>(() => Build(new GameSession("A", scopes.Create())));
        Assert.Throws<ArgumentException>(() => Build(new GameSession(" ", scopes.Create())));
        Assert.Throws<ArgumentException>(() => Build(new GameSession("B", null!)));
    }

    [Fact]
    public async Task RepeatedStartDoesNotResetOwnership_AndStoppedHostCannotBeReused()
    {
        await using var runtime = Create();
        Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("A", "worker-2").WaitAsync(Limit));
        runtime.Start();
        Assert.Equal("worker-2", Owner(runtime, "A").WorkerId);
        Assert.Equal(2, runtime.RunningWorkerCount);
        await runtime.StopAsync().WaitAsync(Limit);
        Assert.Throws<InvalidOperationException>(runtime.Start);
        Assert.Equal(TransferResult.Stopped, await runtime.TransferAsync("A", "worker-1"));
    }

    [Fact]
    public void DirectDeliveryToNonOwnerCannotConsumeInboxQuota()
    {
        using var inbox = new BlockingCollection<ICommand>(1);
        var worker = new GameWorker(inbox, new Dictionary<string, ScheduledGame>(), (_, error) => throw error);
        Assert.Throws<InvalidOperationException>(() => worker.TryEnqueue(new("A", new Command(() => { }))));
        Assert.Empty(inbox);
    }

    [Fact]
    public async Task InvalidOrRedundantRequests_KeepOriginalRoute()
    {
        await using var runtime = Create();
        Assert.Equal(TransferResult.UnknownGame, await runtime.TransferAsync("unknown", "worker-2"));
        Assert.Equal(TransferResult.UnknownWorker, await runtime.TransferAsync("A", "worker-3"));
        Assert.Equal(TransferResult.AlreadyAssigned, await runtime.TransferAsync("A", "worker-1"));
        Assert.Equal("worker-1", Owner(runtime, "A").WorkerId);
    }
}

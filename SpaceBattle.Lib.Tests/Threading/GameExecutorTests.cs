using System.Collections.Concurrent;
using App;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public sealed class GameExecutorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private sealed class Command(Action action) : ICommand { public void Execute() => action(); }
    private static ICommand Fatal(ICommand command, Exception error) => throw new InvalidOperationException("fatal", error);

    [Fact]
    public void Dispatcher_LeasesDifferentGamesConcurrently_BuffersArrivals_AndPreservesOrder()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new CountdownEvent(2);
        using var inbox = new BlockingCollection<ICommand>(128);
        using var pool = new GameExecutorPool(2);
        var records = new ConcurrentQueue<(string Game, int Command)>();
        var threads = new ConcurrentDictionary<int, byte>();
        var clock = new StepClock();
        ScheduledGame Game() => new(TimeSpan.FromTicks(1), clock, command => command, Fatal);
        var a = Game();
        var b = Game();
        var c = Game();
        var worker = new GameWorker(inbox, new Dictionary<string, ScheduledGame> { ["a"] = a, ["b"] = b, ["c"] = c }, Fatal, executors: pool);
        var activeA = 0;
        var overlap = 0;
        void Enqueue(string id, int number, bool block = false) => Assert.True(worker.TryEnqueue(new(id, new Command(() =>
        {
            if (id == "a" && Interlocked.Increment(ref activeA) != 1) Interlocked.Increment(ref overlap);
            try
            {
                threads.TryAdd(Environment.CurrentManagedThreadId, 0);
                if (block) { entered.Signal(); Assert.True(release.Wait(Timeout)); }
                records.Enqueue((id, number));
            }
            finally { if (id == "a") Interlocked.Decrement(ref activeA); }
        }))));
        pool.Start();
        try
        {
            Enqueue("a", 0, true);
            Enqueue("b", 0, true);
            worker.RunIteration();
            Assert.True(entered.Wait(Timeout));
            Assert.Equal(2, threads.Count);
            for (int i = 1; i <= 50; i++) Enqueue("a", i);
            Enqueue("c", 0);
            worker.RunIteration();
            worker.RunIteration();
            // Both executors are blocked: no third thread and no second owner of a.
            Assert.Empty(records);
            Assert.False(worker.IsGameIdle("a"));
            release.Set();
            Pump(worker, () => records.Count == 53);
            Pump(worker, () => worker.IsGameIdle("a") && worker.IsGameIdle("b") && worker.IsGameIdle("c"));
            Assert.Equal(0, overlap);
            Assert.Equal(Enumerable.Range(0, 51), records.Where(item => item.Game == "a").Select(item => item.Command));
            Assert.Equal(2, threads.Count);
            worker.RunIteration();
            Assert.Equal(53, records.Count);
        }
        finally { release.Set(); }
    }

    [Fact]
    public void BlockedGame_DoesNotPreventAnotherGameFromUsingFreeExecutor()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var otherDone = new ManualResetEventSlim();
        using var inbox = new BlockingCollection<ICommand>();
        using var pool = new GameExecutorPool(2);
        ScheduledGame Game() => new(TimeSpan.FromMilliseconds(1), TimeProvider.System, c => c, Fatal);
        var worker = new GameWorker(inbox, new Dictionary<string, ScheduledGame> { ["a"] = Game(), ["b"] = Game() }, Fatal, executors: pool);
        pool.Start();
        try
        {
            Assert.True(worker.TryEnqueue(new("a", new Command(() => { entered.Set(); Assert.True(release.Wait(Timeout)); }))));
            worker.RunIteration();
            Assert.True(entered.Wait(Timeout));
            Assert.True(worker.TryEnqueue(new("b", new Command(otherDone.Set))));
            worker.RunIteration();
            Assert.True(otherDone.Wait(Timeout));
            Assert.False(release.IsSet);
        }
        finally { release.Set(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Executor_RestoresActualIocScope_AfterSuccessOrFailure(bool fails)
    {
        using var testScope = IoCTestScope.Enter();
        var scopes = new GameScopeFactory(() => { });
        var gameScope = scopes.Create();
        var scheduler = new GameScheduler();
        using var pool = new GameExecutorPool(1);
        object? previous = null;
        object? after = null;
        int thread = 0;
        var game = new ScheduledGame(TimeSpan.FromMilliseconds(1), TimeProvider.System,
            command => new Command(() =>
            {
                previous = Ioc.Resolve<object>("IoC.Scope.Current");
                try { scopes.Execute(gameScope, command); }
                finally { after = Ioc.Resolve<object>("IoC.Scope.Current"); }
            }), (_, _) => new Command(() =>
            {
                Assert.Same(gameScope, Ioc.Resolve<object>("IoC.Scope.Current"));
                throw new InvalidOperationException("handler failed");
            }));
        game.Receive(new Command(() =>
        {
            thread = Environment.CurrentManagedThreadId;
            Assert.Same(gameScope, Ioc.Resolve<object>("IoC.Scope.Current"));
            if (fails) throw new InvalidOperationException("command failed");
        }));
        scheduler.NotifyReady(game);
        Assert.True(scheduler.TryLease(out var slot));
        pool.Start();
        pool.Dispatch(slot);
        GameExecutorPool.Completion? completion = null;
        Assert.True(SpinWait.SpinUntil(() => pool.TryComplete(out completion!), Timeout));
        Assert.Equal(fails, completion!.Error is not null);
        Assert.Same(previous, after);
        Assert.NotNull(previous);
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
        scheduler.Complete(slot);
        Assert.False(scheduler.TryLease(out _));
    }

    [Fact]
    public async Task Runtime_RejectsInvalidAssignments_AndSnapshotsOnlyAfterSuccessfulRun()
    {
        var scopes = new GameScopeFactory(() => { });
        GameServerRuntime Runtime(params GameSession[] games) =>
            new(1, 1, TimeSpan.FromTicks(1), games, scopes, Fatal);
        var game = new GameSession("g", scopes.Create());
        Assert.Throws<ArgumentException>(() => Runtime(game, game));
        Assert.Throws<ArgumentException>(() => Runtime(game with { Scope = null! }));
        Assert.Throws<ArgumentException>(() => Runtime(game with { Id = " " }));
        Assert.Throws<ArgumentException>(() => Runtime(game with { WorkerId = "worker-2" }));
        await using var stopped = Runtime(game);
        await stopped.StopAsync().WaitAsync(Timeout);
        Assert.Throws<InvalidOperationException>(stopped.Start);
        Assert.Throws<InvalidOperationException>(() => stopped.StoppedRoutes());

        await using var runtime = Runtime(game);
        runtime.Start();
        runtime.Start();
        Assert.Equal(1, runtime.RunningWorkerCount);
        await runtime.StopAsync().WaitAsync(Timeout);
        Assert.Throws<InvalidOperationException>(runtime.Start);
        Assert.Equal("worker-1", runtime.StoppedRoutes()["g"]);
    }

    [Fact]
    public async Task Runtime_BacklogIncludesRunningAndBufferedCommands_StopClosesAdmissionAndJoins()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var scopes = new GameScopeFactory(() => { });
        await using var runtime = new GameServerRuntime(1, 3, TimeSpan.FromMilliseconds(1),
            [new("a", scopes.Create()), new("b", scopes.Create())], scopes, Fatal, 2);
        runtime.Start();
        Assert.True(runtime.TryGet("a", out var a));
        Assert.True(runtime.TryGet("b", out var b));
        var order = new ConcurrentQueue<int>();
        try
        {
            a.Receive(new Command(() => { entered.Set(); Assert.True(release.Wait(Timeout)); order.Enqueue(0); }));
            Assert.True(entered.Wait(Timeout));
            a.Receive(new Command(() => order.Enqueue(1)));
            a.Receive(new Command(() => order.Enqueue(2)));
            Assert.Equal(SubmissionReasons.QueueFull, Assert.Throws<InvalidOperationException>(() => b.Receive(new Command(() => { }))).Message);
            var stopping = runtime.StopAsync();
            Assert.False(stopping.IsCompleted);
            Assert.Equal(SubmissionReasons.ServerStopped, Assert.Throws<InvalidOperationException>(() => b.Receive(new Command(() => { }))).Message);
            release.Set();
            await stopping.WaitAsync(Timeout);
            Assert.Equal(new[] { 0, 1, 2 }, order);
            Assert.Equal(0, runtime.RunningWorkerCount);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task FatalExecutorFailure_JoinsLiveLeaseBeforeReplacement_ThenDrainsBacklog()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var crashed = new ManualResetEventSlim();
        var scopes = new GameScopeFactory(() => { });
        var runtime = new GameServerRuntime(1, 8, TimeSpan.FromTicks(1),
            [new("a", scopes.Create()), new("b", scopes.Create())], scopes,
            (_, _) => { crashed.Set(); throw new InvalidOperationException("fatal handler"); }, 2);
        var activeA = 0;
        var overlap = 0;
        var completed = 0;
        runtime.Start();
        runtime.TryGet("a", out var a);
        runtime.TryGet("b", out var b);
        try
        {
            a.Receive(new Command(() =>
            {
                Interlocked.Increment(ref activeA);
                entered.Set();
                try { Assert.True(release.Wait(Timeout)); }
                finally { Interlocked.Decrement(ref activeA); }
            }));
            Assert.True(entered.Wait(Timeout));
            a.Receive(new Command(() => { if (Volatile.Read(ref activeA) != 0) overlap++; completed++; }));
            b.Receive(new Command(() => throw new InvalidOperationException("boom")));
            Assert.True(crashed.Wait(Timeout));
            Assert.True(SpinWait.SpinUntil(() => runtime.Observe().Single().Faulted, Timeout));
            Assert.Equal(0, runtime.RecoveredWorkerCount);
            Assert.Equal(1, runtime.Observe().Single().BusyExecutors);
            Assert.Equal(0, runtime.Observe().Single().AvailableExecutors);
            Assert.Equal(SubmissionReasons.ServerStopped,
                Assert.Throws<InvalidOperationException>(() => a.Receive(new Command(() => completed++))).Message);
            // Closing/draining must remain pending while a owns a live lease.
            var stopping = runtime.StopAsync();
            Assert.False(stopping.IsCompleted);

            release.Set();
            await stopping.WaitAsync(Timeout);
            Assert.Equal(1, runtime.RecoveredWorkerCount);
            Assert.Equal(0, overlap);
            Assert.Equal(1, completed);
            Assert.Equal(0, runtime.RunningWorkerCount);
        }
        finally
        {
            release.Set();
            try { await runtime.DisposeAsync(); }
            catch (AggregateException) { }
        }
    }

    private static void Pump(GameWorker worker, Func<bool> done)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!done()) { timeout.Token.ThrowIfCancellationRequested(); worker.RunIteration(); }
    }

    [Fact]
    public async Task Shutdown_ReportsFailureReturnedAfterLastCommandReservationWasReleased()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var scopes = new FailingReturnScopes(entered, release);
        var runtime = new GameServerRuntime(1, 1, TimeSpan.FromTicks(1),
            [new("a", scopes.Create())], scopes, Fatal, 1);
        runtime.Start();
        runtime.TryGet("a", out var receiver);
        try
        {
            receiver.Receive(new Command(() => { }));
            Assert.True(entered.Wait(Timeout));
            var stopping = runtime.StopAsync();
            Assert.False(stopping.IsCompleted);
            release.Set();
            await Assert.ThrowsAsync<AggregateException>(() => stopping.WaitAsync(Timeout));
            Assert.Equal(0, runtime.RunningWorkerCount);
            Assert.Equal(LifecyclePhase.Faulted, runtime.Phase);
            Assert.Equal(LifecyclePhase.Faulted, Assert.Single(runtime.Workers()).Phase);
        }
        finally
        {
            release.Set();
            try { await runtime.DisposeAsync(); }
            catch (AggregateException) { }
        }
    }

    private sealed class FailingReturnScopes(ManualResetEventSlim entered, ManualResetEventSlim release) : IGameScopeFactory
    {
        private readonly GameScopeFactory _inner = new(() => { });
        public object Create() => _inner.Create();
        public void Execute(object scope, ICommand command)
        {
            _inner.Execute(scope, command);
            entered.Set();
            if (!release.Wait(Timeout)) throw new TimeoutException();
            throw new InvalidOperationException("Failure at quantum return.");
        }
    }

    private sealed class StepClock : TimeProvider
    {
        private long _time;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Increment(ref _time);
    }
}

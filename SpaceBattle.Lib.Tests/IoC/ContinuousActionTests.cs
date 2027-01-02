using App;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public sealed class ContinuousActionTests
{
    private sealed class Command(Action run) : ICommand
    {
        public void Execute() => run();
    }

    private sealed class Receiver(Action<ICommand> receive) : ICommandReceiver
    {
        public void Receive(ICommand command) => receive(command);
    }

    private sealed class StepClock : TimeProvider
    {
        private long _time;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ++_time;
    }

    private static void Register(ICommandReceiver receiver)
    {
        Ioc.Resolve<App.ICommand>("IoC.Register", "Game.CommandReceiver",
            (Func<object[], object>)(_ => receiver)).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.Tick",
            (Func<object[], object>)(args => new Command((Action)args[0]))).Execute();
        new RegisterIoCDependencySendCommand().Execute();
        new RegisterIoCDependencyActionsStart().Execute();
        new RegisterIoCDependencyActionsStop().Execute();
    }

    private static Dictionary<string, object> Order(Action tick, string? id = null)
    {
        var order = new Dictionary<string, object> { ["operation"] = "Tick", ["obj"] = tick };
        if (id is not null) order["actionId"] = id;
        return order;
    }

    private static ICommand Start(Dictionary<string, object> order) => Ioc.Resolve<ICommand>("Actions.Start", order);
    private static ICommand Stop(string id) =>
        Ioc.Resolve<ICommand>("Actions.Stop", new Dictionary<string, object> { ["actionId"] = id });

    [Fact]
    public void StoppingOneActionLeavesOtherActionAndOrdinaryCommandsRunnable()
    {
        using var scope = IoCTestScope.Enter();
        var game = new ScheduledGame(TimeSpan.FromTicks(1), new StepClock(), command => command,
            (_, error) => throw error);
        Register(game);
        var log = new List<string>();
        var first = Order(() => log.Add("A"), "first");
        var second = Order(() => log.Add("B"));
        var start = Start(first);
        Assert.False(game.HasWork);
        start.Execute();
        start.Execute();
        Start(second).Execute();
        game.Execute();
        game.Execute();
        Assert.Equal(["A", "B"], log);

        Stop("first").Execute();
        Stop("first").Execute();
        game.Receive(new Command(() => log.Add("ordinary")));
        game.Execute(); // queued A
        game.Execute(); // B
        game.Execute(); // ordinary
        game.Execute(); // B
        Assert.Equal(["A", "B", "B", "ordinary", "B"], log);
        Ioc.Resolve<ICommand>("Actions.Stop", second).Execute();
        game.Execute();
        Assert.False(game.HasWork);
    }

    [Fact]
    public void DuplicateIdDoesNotReplaceActionAndOldStopCannotCancelNewRun()
    {
        using var scope = IoCTestScope.Enter();
        var queue = new Queue<ICommand>();
        Register(new Receiver(queue.Enqueue));
        var count = 0;
        Start(Order(() => count++, "move")).Execute();
        var oldStop = Stop("move");
        var next = Start(Order(() => count += 10, "move"));
        Assert.Throws<InvalidOperationException>(next.Execute);
        Assert.Single(queue);
        queue.Dequeue().Execute();
        oldStop.Execute();
        next.Execute();
        oldStop.Execute();
        queue.Dequeue().Execute();
        queue.Dequeue().Execute();
        Assert.Equal(11, count);
        Stop("move").Execute();
        queue.Dequeue().Execute();
        Assert.Empty(queue);
    }

    [Fact]
    public void StopDuringOperationPreventsResubmission()
    {
        using var scope = IoCTestScope.Enter();
        var queue = new Queue<ICommand>();
        Register(new Receiver(queue.Enqueue));
        Start(Order(() => Stop("turn").Execute(), "turn")).Execute();
        queue.Dequeue().Execute();
        Assert.Empty(queue);
    }

    [Theory]
    [InlineData("send")]
    [InlineData("operation")]
    [InlineData("repeat")]
    public void FailurePropagatesAndReleasesId(string stage)
    {
        using var scope = IoCTestScope.Enter();
        var queue = new Queue<ICommand>();
        var error = new InvalidOperationException(stage);
        var reject = stage == "send";
        Register(new Receiver(command =>
        {
            if (reject) throw error;
            queue.Enqueue(command);
        }));
        var start = Start(Order(() =>
        {
            if (stage == "operation") throw error;
            reject = true;
        }, "move"));
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() =>
        {
            start.Execute();
            queue.Dequeue().Execute();
        }));
        Assert.Empty(queue);
        reject = false;
        Start(Order(() => Stop("move").Execute(), "move")).Execute();
        queue.Dequeue().Execute();
        Assert.Empty(queue);
    }

    [Fact]
    public void SameIdInNestedScopesCanBeStoppedIndependently()
    {
        using var caller = IoCTestScope.Enter();
        var parent = new Queue<ICommand>();
        var child = new Queue<ICommand>();
        var count = 0;
        Register(new Receiver(parent.Enqueue));
        Start(Order(() => count++, "move")).Execute();
        var scopes = new GameScopeFactory(() => Register(new Receiver(child.Enqueue)));
        var scope = scopes.Create();
        scopes.Execute(scope, new Command(() =>
        {
            Start(Order(() => count += 10, "move")).Execute();
            Stop("move").Execute();
            child.Dequeue().Execute();
        }));
        parent.Dequeue().Execute();
        Assert.Equal(1, count);
        Assert.Empty(child);
        Assert.Single(parent);
        Stop("move").Execute();
        parent.Dequeue().Execute();
        Assert.Empty(parent);
    }

    [Fact]
    public void StopBeforeFirstSendCancelsStartAndInvalidIdIsRejected()
    {
        using var scope = IoCTestScope.Enter();
        var queue = new Queue<ICommand>();
        Register(new Receiver(queue.Enqueue));
        Assert.Throws<ArgumentException>(() => Start(Order(() => { }, " ")));
        var order = Order(() => { }, "move");
        var start = Start(order);
        Ioc.Resolve<ICommand>("Actions.Stop", order).Execute();
        start.Execute();
        Assert.Empty(queue);
    }

    [Fact]
    public async Task QueuedStopLeavesWorkerRunningAndReleasesBacklog()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var scopes = new GameScopeFactory(() => { });
        var gameScope = scopes.Create();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var runtime = new GameServerRuntime(1, 4, TimeSpan.FromTicks(1),
            [new("game", gameScope)], scopes, (_, error) => new Command(() => done.TrySetException(error)));
        Assert.True(runtime.TryGet("game", out var receiver));
        runtime.Start();
        var count = 0;
        receiver.Receive(new Command(() =>
        {
            Register(receiver);
            Start(Order(() =>
            {
                Assert.Same(gameScope, Ioc.Resolve<object>("IoC.Scope.Current"));
                if (++count == 2)
                {
                    receiver.Receive(Stop("move"));
                    receiver.Receive(new Command(() => done.TrySetResult()));
                }
            }, "move")).Execute();
        }));

        await done.Task.WaitAsync(timeout);
        Assert.True(SpinWait.SpinUntil(() => runtime.Workers().Single().Pending == 0, timeout));
        Assert.Equal(2, count);
        Assert.Equal(1, runtime.RunningWorkerCount);
        await runtime.StopAsync().WaitAsync(timeout);
    }
}

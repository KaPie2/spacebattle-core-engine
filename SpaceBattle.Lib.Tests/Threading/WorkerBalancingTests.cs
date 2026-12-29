using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests;

public sealed class WorkerBalancingTests
{
    private sealed class Clock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public long Ticks { get; set; }
        public override long GetTimestamp() => Ticks;
    }

    private static WorkerStatus Busy(string id = "A") => new(id, 6, 8, 1, 1,
        [new("running", 4, false, true), new("waiting", 2, false)]);

    private static WorkerStatus Free(string id = "B") => new(id, 0, 8, 1, 0, []);

    [Fact]
    public void Observe_RequiresConsecutiveSamplesForSamePair_AndCooldownBeforeReverse()
    {
        var clock = new Clock();
        var balancer = new WorkerBalancer(new SpareExecutorStrategy(), 2, TimeSpan.FromSeconds(30), clock);
        Assert.Null(balancer.Observe([Busy(), Free()]));
        Assert.Null(balancer.Observe([Free("A"), Free()]));
        Assert.Null(balancer.Observe([Busy(), Free()]));
        Assert.Null(balancer.Observe([Busy(), Free("C")]));
        Assert.Null(balancer.Observe([Busy(), Free()]));
        var rotated = Busy() with { Games = [new("running", 4, false), new("waiting", 2, false, true)] };
        Assert.Equal(new WorkerMove("running", "A", "B"), balancer.Observe([rotated, Free()]));
        clock.Ticks = TimeSpan.FromSeconds(29).Ticks;
        Assert.Null(balancer.Observe([Busy("B"), Free("A")]));
        Assert.Null(balancer.Observe([Busy("B"), Free("A")]));
        clock.Ticks = TimeSpan.FromSeconds(30).Ticks;
        Assert.Null(balancer.Observe([Busy("B"), Free("A")]));
        Assert.Equal(new WorkerMove("waiting", "B", "A"), balancer.Observe([Busy("B"), Free("A")]));
    }

    [Fact]
    public void Select_RequiresAWaitingGameAndSpareExecutorWithEnoughQuota()
    {
        var strategy = new SpareExecutorStrategy();
        Assert.Null(strategy.Select([Busy()]));
        Assert.Null(strategy.Select([Busy(), Busy("B")]));
        Assert.Null(strategy.Select([Busy() with { Phase = LifecyclePhase.Stopping }, Free()]));
        Assert.Null(strategy.Select([Busy(), Free() with { Phase = LifecyclePhase.Faulted }]));
        Assert.Null(strategy.Select([Busy() with { Executors = 2 }, Free()]));
        Assert.Null(strategy.Select([Busy(), Free() with { Capacity = 1 }]));
        Assert.Null(strategy.Select([Busy(), Free() with { Pending = 1, Games = [new("queued", 1, false)] }]));
        Assert.Null(strategy.Select([Busy() with
        {
            Games = [new("running", 4, false, true), new("empty", 0, false), new("moving", 2, true)]
        },
            Free()]));
        Assert.Equal(new WorkerMove("waiting", "A", "B"),
            strategy.Select([Busy(), Free("C"), Free() with { Capacity = 2 }]));
    }

    [Fact]
    public void Select_PicksLargestFittingGameAndLeastLoadedDestination()
    {
        var source = Busy() with
        {
            Pending = 8,
            Games = [new("running", 1, false, true), new("small", 1, false), new("larger", 2, false), new("large", 4, false)]
        };
        var other = Free("C") with { Executors = 2, Pending = 1, BusyExecutors = 1, Games = [new("other", 1, false, true)] };
        var strategy = new SpareExecutorStrategy();
        Assert.Equal(new WorkerMove("large", "A", "B"), strategy.Select([other, source, Free()]));
        Assert.Equal(new WorkerMove("larger", "A", "B"), strategy.Select([source, Free() with { Capacity = 3 }]));
    }

    [Fact]
    public void InvalidSamplingSettingsFailBeforeStarting()
    {
        var strategy = new SpareExecutorStrategy();
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkerBalancer(strategy, 0, TimeSpan.FromSeconds(1), new Clock()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkerBalancer(strategy, 1, TimeSpan.Zero, new Clock()));
    }
}

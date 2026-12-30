using Moq;

namespace SpaceBattle.Lib.Tests;

public class WorkerSupervisorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReplacement_RetainsPendingUntilSuccessfulStart(bool failStart)
    {
        var pending = new GameCommandMessage("g", new EmptyCommand());
        var old = new Mock<ISupervisedWorker>();
        old.SetupGet(worker => worker.WorkerId).Returns("w");
        old.SetupGet(worker => worker.AssignedGames).Returns(["g"]);
        old.SetupGet(worker => worker.IsFaulted).Returns(true);
        old.SetupSequence(worker => worker.DrainPendingCommands())
            .Returns([pending]).Returns(Array.Empty<GameCommandMessage>());
        var failed = new Mock<ISupervisedWorker>();
        failed.Setup(worker => worker.Start()).Throws(new InvalidOperationException("start failed"));
        var replacement = new Mock<ISupervisedWorker>();
        replacement.SetupGet(worker => worker.WorkerId).Returns("w");
        replacement.SetupGet(worker => worker.AssignedGames).Returns(["g"]);
        replacement.Setup(worker => worker.TryEnqueue(It.IsAny<GameCommandMessage>())).Returns(true);
        int attempts = 0;
        var factory = new DelegateWorkerFactory((_, _, commands) =>
        {
            Assert.Equal(new[] { pending }, commands);
            if (++attempts == 1)
            {
                if (failStart) return failed.Object;
                throw new InvalidOperationException("factory failed");
            }
            return replacement.Object;
        });
        var router = new GameCommandRouter();
        var supervisor = new WorkerSupervisor(router, factory);
        supervisor.RegisterWorker(old.Object);

        Assert.Throws<InvalidOperationException>(() => supervisor.TryRecoverFaultedWorker("w"));
        Assert.Same(old.Object, supervisor.GetWorker("w"));
        Assert.True(supervisor.TryRecoverFaultedWorker("w"));
        Assert.Same(replacement.Object, supervisor.GetWorker("w"));
        Assert.Equal(CommandRoutingResult.Accepted, router.Route("g", new EmptyCommand()));
        old.Verify(worker => worker.DrainPendingCommands(), Times.Once);
        if (failStart) failed.Verify(worker => worker.StopAndRevokeOwnership(), Times.Once);
    }

    [Fact]
    public void Supervisor_ValidatesArgumentsAndDuplicateWorkers()
    {
        var router = new GameCommandRouter();
        var factory = new Mock<ISupervisedWorkerFactory>().Object;

        Assert.Throws<ArgumentNullException>(() => new WorkerSupervisor(null!, factory));
        Assert.Throws<ArgumentNullException>(() => new WorkerSupervisor(router, null!));

        var supervisor = new WorkerSupervisor(router, factory);
        Assert.Throws<ArgumentNullException>(() => supervisor.RegisterWorker(null!));
        Assert.Throws<ArgumentException>(() => supervisor.GetWorker(" "));
        Assert.Throws<ArgumentException>(() => supervisor.TryRecoverFaultedWorker(" "));

        var worker = new Mock<ISupervisedWorker>();
        worker.SetupGet(w => w.WorkerId).Returns("w-1");
        worker.SetupGet(w => w.AssignedGames).Returns(["g-1"]);

        supervisor.RegisterWorker(worker.Object);
        Assert.Same(worker.Object, supervisor.GetWorker("w-1"));
        Assert.Throws<ArgumentException>(() => supervisor.RegisterWorker(worker.Object));
        Assert.False(supervisor.TryRecoverFaultedWorker("missing"));
    }

    [Fact]
    public void Supervisor_DoesNotReplaceLiveOrGracefullyStoppedWorker()
    {
        var router = new GameCommandRouter();
        var factory = new Mock<ISupervisedWorkerFactory>(MockBehavior.Strict);
        var supervisor = new WorkerSupervisor(router, factory.Object);

        // Живой (даже зависший) воркер не заменяется вторым владельцем
        var liveWorker = new Mock<ISupervisedWorker>();
        liveWorker.SetupGet(w => w.WorkerId).Returns("live");
        liveWorker.SetupGet(w => w.IsAlive).Returns(true);
        liveWorker.SetupGet(w => w.IsFaulted).Returns(false);
        liveWorker.SetupGet(w => w.AssignedGames).Returns(["g-live"]);

        // Штатно остановленный воркер тоже не считается упавшим
        var stoppedWorker = new Mock<ISupervisedWorker>();
        stoppedWorker.SetupGet(w => w.WorkerId).Returns("stopped");
        stoppedWorker.SetupGet(w => w.IsAlive).Returns(false);
        stoppedWorker.SetupGet(w => w.IsFaulted).Returns(false);
        stoppedWorker.SetupGet(w => w.AssignedGames).Returns(["g-stopped"]);

        supervisor.RegisterWorker(liveWorker.Object);
        supervisor.RegisterWorker(stoppedWorker.Object);

        Assert.Equal(0, supervisor.RecoverFaultedWorkers());
        factory.VerifyNoOtherCalls();
    }

    [Fact]
    public void Supervisor_RevokesOldOwnershipBeforeStartingReplacement()
    {
        var router = new GameCommandRouter();
        var pending = new GameCommandMessage("g-1", new EmptyCommand());

        var oldWorker = new Mock<ISupervisedWorker>();
        var sequence = 0;
        var revokeOrder = 0;
        var createOrder = 0;
        var startOrder = 0;

        oldWorker.SetupGet(w => w.WorkerId).Returns("worker-1");
        oldWorker.SetupGet(w => w.IsAlive).Returns(false);
        oldWorker.SetupGet(w => w.IsFaulted).Returns(true);
        oldWorker.SetupGet(w => w.AssignedGames).Returns(["g-1"]);
        oldWorker.Setup(w => w.DrainPendingCommands()).Returns([pending]);
        oldWorker.Setup(w => w.StopAndRevokeOwnership()).Callback(() => revokeOrder = ++sequence);

        var replacement = new Mock<ISupervisedWorker>();
        replacement.SetupGet(w => w.WorkerId).Returns("worker-1");
        replacement.SetupGet(w => w.AssignedGames).Returns(["g-1"]);
        replacement.Setup(w => w.Start()).Callback(() => startOrder = ++sequence);
        replacement.Setup(w => w.TryEnqueue(It.IsAny<GameCommandMessage>())).Returns(true);

        IReadOnlyList<GameCommandMessage>? passedPending = null;
        var factory = new Mock<ISupervisedWorkerFactory>();
        factory.Setup(f => f.CreateReplacement("worker-1", It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<GameCommandMessage>>()))
            .Callback<string, IReadOnlyList<string>, IReadOnlyList<GameCommandMessage>>((_, _, cmds) =>
            {
                createOrder = ++sequence;
                passedPending = cmds;
            })
            .Returns(replacement.Object);

        var supervisor = new WorkerSupervisor(router, factory.Object);
        supervisor.RegisterWorker(oldWorker.Object);
        Assert.Equal(1, supervisor.RecoverFaultedWorkers());

        // Старое владение исключено до создания и старта замены
        Assert.True(revokeOrder > 0);
        Assert.True(revokeOrder < createOrder);
        Assert.True(createOrder < startOrder);

        Assert.Equal([pending], passedPending);

        // Маршрутизатор теперь отправляет команды новому воркеру
        Assert.Same(replacement.Object, supervisor.GetWorker("worker-1"));
        Assert.Equal(CommandRoutingResult.Accepted, router.Route("g-1", new EmptyCommand()));
        replacement.Verify(r => r.TryEnqueue(It.IsAny<GameCommandMessage>()), Times.Once);
        oldWorker.Verify(o => o.TryEnqueue(It.IsAny<GameCommandMessage>()), Times.Never);
    }

    [Fact]
    public void Recovery_UsesCurrentAssignments_AndPreservesMovedAndProxiedRoutes()
    {
        var router = new GameCommandRouter();
        var old = new Mock<ISupervisedWorker>();
        old.SetupGet(w => w.WorkerId).Returns("w");
        old.SetupGet(w => w.IsFaulted).Returns(true);
        old.SetupGet(w => w.AssignedGames).Returns(["moved", "stays"]);
        old.Setup(w => w.DrainPendingCommands()).Returns([]);
        var replacement = new Mock<ISupervisedWorker>();
        replacement.SetupGet(w => w.AssignedGames).Returns(["stays"]);
        var supervisor = new WorkerSupervisor(router, new DelegateWorkerFactory((_, ids, _) =>
        {
            Assert.Equal("stays", Assert.Single(ids));
            return replacement.Object;
        }));
        var proxy = new Mock<IWorkerInbox>();
        proxy.Setup(p => p.TryEnqueue(It.IsAny<GameCommandMessage>())).Returns(true);
        router.SetRoute("stays", proxy.Object);
        supervisor.RegisterWorker(old.Object);
        var other = new Mock<IWorkerInbox>();
        other.Setup(p => p.TryEnqueue(It.IsAny<GameCommandMessage>())).Returns(true);
        router.SetRoute("moved", other.Object);
        old.SetupGet(w => w.AssignedGames).Returns(["stays"]);
        Assert.True(supervisor.TryRecoverFaultedWorker("w"));
        Assert.Equal(CommandRoutingResult.Accepted, router.Route("stays", new EmptyCommand()));
        Assert.Equal(CommandRoutingResult.Accepted, router.Route("moved", new EmptyCommand()));
        proxy.Verify(p => p.TryEnqueue(It.IsAny<GameCommandMessage>()), Times.Once);
        other.Verify(p => p.TryEnqueue(It.IsAny<GameCommandMessage>()), Times.Once);
    }

    private sealed class DelegateWorkerFactory(
        Func<string, IReadOnlyList<string>, IReadOnlyList<GameCommandMessage>, ISupervisedWorker> create) : ISupervisedWorkerFactory
    {
        public ISupervisedWorker CreateReplacement(string workerId, IReadOnlyList<string> assignedGames, IReadOnlyList<GameCommandMessage> pendingCommands)
            => create(workerId, assignedGames, pendingCommands);
    }
}

using System.Collections.Concurrent;
using System.Text.Json;
using Moq;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests;

public class RemoteGameMigrationTests
{
    private static GameMigrationPackage Package(string opId = "op-1", string gameId = "game-1", string src = "srv-a", string dst = "srv-b")
        => new(opId, gameId, src, dst, 3, JsonSerializer.SerializeToElement(new { fuel = 40 }), []);

    [Fact]
    public async Task MutualConcurrentMigration_BetweenTwoServers_CompletesWithoutDeadlock()
    {
        // Два сервера одновременно переносят игры навстречу друг другу (A->B и B->A) без взаимных блокировок
        var serverA = new InMemoryServerNode("srv-a", "game-1");
        var serverB = new InMemoryServerNode("srv-b", "game-2");
        var bus = new InMemoryMigrationBus(serverA, serverB);

        serverA.BindTransport(bus);
        serverB.BindTransport(bus);

        var taskAB = serverA.Coordinator.MigrateOutAsync("game-1", "srv-b", TimeSpan.FromSeconds(5));
        var taskBA = serverB.Coordinator.MigrateOutAsync("game-2", "srv-a", TimeSpan.FromSeconds(5));

        var results = await Task.WhenAll(taskAB, taskBA).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, r => Assert.Equal(MigrationStatus.Completed, r.Status));
        Assert.True(serverB.ImportedPackages.ContainsKey("game-1"));
        Assert.True(serverA.ImportedPackages.ContainsKey("game-2"));
        Assert.NotNull(serverA.InstalledProxies["game-1"]);
        Assert.NotNull(serverB.InstalledProxies["game-2"]);

        // Поздняя команда, пришедшая на старый сервер A для game-1, пересылается на сервер B неблокирующим прокси
        var lateEnvelope = new RemoteCommandEnvelope("game-1", "Move", JsonSerializer.SerializeToElement(new { x = 5 }), 3, "late-1");
        Assert.True(serverA.InstalledProxies["game-1"].TryEnqueueLateCommand(lateEnvelope));
        Assert.True(serverA.InstalledProxies["game-1"].HasWork);

        serverA.InstalledProxies["game-1"].Execute();

        Assert.False(serverA.InstalledProxies["game-1"].HasWork);
        Assert.Single(serverB.ForwardedCommands);
        Assert.Equal("late-1", serverB.ForwardedCommands[0].CommandId);
    }

    [Fact]
    public async Task TimeoutProducesIndeterminate_DoesNotAutoRollback_AndReconcilesLaterByOperationId()
    {
        var sourceHost = new Mock<IMigrationSourceGameHost>();
        sourceHost.Setup(h => h.PrepareExport("game-1", "srv-b", It.IsAny<string>()))
            .Returns((string game, string dst, string op) => Package(op, game, "srv-a", dst));

        var transport = new Mock<IRemoteMigrationTransport>();
        // Сетевой таймаут при отправке (приёмник успел принять, но ACK потерялся)
        transport.Setup(t => t.SendMigrationAsync(It.IsAny<GameMigrationPackage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("network timeout"));

        var coordinator = new RemoteGameMigrationCoordinator(sourceHost.Object, transport.Object);

        var initial = await coordinator.MigrateOutAsync("game-1", "srv-b", TimeSpan.FromSeconds(2));
        Assert.Equal(MigrationStatus.Indeterminate, initial.Status);
        // Критическое правило АР-11: таймаут НЕ вызывает автоматический откат локальной игры
        sourceHost.Verify(h => h.ResumeExportedGame(It.IsAny<string>()), Times.Never);

        // Повторный запрос статуса также может временно не дойти -> всё ещё Indeterminate
        transport.Setup(t => t.QueryStatusAsync("srv-b", initial.OperationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("temporary outage"));
        var stillUnknown = await coordinator.ReconcileIndeterminateAsync(initial.OperationId, TimeSpan.FromSeconds(2));
        Assert.Equal(MigrationStatus.Indeterminate, stillUnknown.Status);
        sourceHost.Verify(h => h.ResumeExportedGame(It.IsAny<string>()), Times.Never);

        // Когда связь восстановилась и приёмник подтвердил Completed -> ставим прокси
        transport.Setup(t => t.QueryStatusAsync("srv-b", initial.OperationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RemoteOperationLookupStatus.Completed);
        var reconciled = await coordinator.ReconcileIndeterminateAsync(initial.OperationId, TimeSpan.FromSeconds(2));
        Assert.Equal(MigrationStatus.Completed, reconciled.Status);
        Assert.NotNull(reconciled.Proxy);
        sourceHost.Verify(h => h.FinalizeExportWithProxy("game-1", "srv-b", reconciled.Proxy!), Times.Once);

        // Повторный вызов Reconcile для завершённой операции возвращает кэшированный результат
        var cached = await coordinator.ReconcileIndeterminateAsync(initial.OperationId, TimeSpan.FromSeconds(2));
        Assert.Equal(MigrationStatus.Completed, cached.Status);
    }

    [Fact]
    public async Task Reconcile_ResumesSourceGame_OnlyWhenTargetReportsNotFoundOrRejected()
    {
        var sourceHost = new Mock<IMigrationSourceGameHost>();
        sourceHost.Setup(h => h.PrepareExport("game-1", "srv-b", It.IsAny<string>()))
            .Returns((string game, string dst, string op) => Package(op, game, "srv-a", dst));

        var transport = new Mock<IRemoteMigrationTransport>();
        transport.Setup(t => t.SendMigrationAsync(It.IsAny<GameMigrationPackage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("lost packet"));
        transport.Setup(t => t.QueryStatusAsync("srv-b", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RemoteOperationLookupStatus.NotFound);

        var coordinator = new RemoteGameMigrationCoordinator(sourceHost.Object, transport.Object);
        var res = await coordinator.MigrateOutAsync("game-1", "srv-b", TimeSpan.FromSeconds(1));
        Assert.Equal(MigrationStatus.Indeterminate, res.Status);

        var reconciled = await coordinator.ReconcileIndeterminateAsync(res.OperationId, TimeSpan.FromSeconds(1));
        Assert.Equal(MigrationStatus.Rejected, reconciled.Status);
        sourceHost.Verify(h => h.ResumeExportedGame("game-1"), Times.Once);

        // Прямой отказ от приёмника сразу безопасно возобновляет игру
        transport.Setup(t => t.SendMigrationAsync(It.IsAny<GameMigrationPackage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameMigrationPackage p, CancellationToken _) => new RemoteMigrationAck(p.OperationId, RemoteAckStatus.Rejected, "busy"));
        var rejected = await coordinator.MigrateOutAsync("game-1", "srv-b", TimeSpan.FromSeconds(1));
        Assert.Equal(MigrationStatus.Rejected, rejected.Status);
        Assert.Equal("busy", rejected.Reason);
    }

    [Fact]
    public void TargetReceiver_IsIdempotentByOperationId_AndPreventsDoubleExecution()
    {
        int activations = 0;
        var receiver = new RemoteMigrationTargetReceiver(pkg =>
        {
            activations++;
            return pkg.GameId != "reject-me";
        });

        Assert.Equal(RemoteOperationLookupStatus.NotFound, receiver.GetStatus("missing-op"));

        var pkg = Package("op-1", "game-1");
        Assert.Equal(RemoteAckStatus.Accepted, receiver.Accept(pkg).Status);
        Assert.Equal(RemoteOperationLookupStatus.Completed, receiver.GetStatus("op-1"));

        // Повторная доставка того же OperationId идемпотентна
        Assert.Equal(RemoteAckStatus.AlreadyAccepted, receiver.Accept(pkg).Status);
        Assert.Equal(1, activations);

        // Другая операция с тем же GameId отклоняется (дважды игра не активируется)
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(Package("op-2", "game-1")).Status);
        Assert.Equal(RemoteOperationLookupStatus.Rejected, receiver.GetStatus("op-2"));
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(Package("op-2", "game-1")).Status);

        // Невалидный пакет или отказ фабрики
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(Package("", "game-x")).Status);
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(Package("op-3", "reject-me")).Status);
    }

    [Fact]
    public void RemoteGameProxy_BoundsQueue_RetriesNonBlockingly_AndDropsAfterMaxRetries()
    {
        var transport = new Mock<IRemoteMigrationTransport>();
        var dropped = new List<RemoteCommandEnvelope>();
        var proxy = new RemoteGameProxy("game-1", "srv-b", transport.Object, capacity: 1, maxRetries: 2, onDropped: dropped.Add);

        proxy.Execute(); // пустой Execute безопасен

        var wrongGame = new RemoteCommandEnvelope("other", "Move", JsonSerializer.SerializeToElement(new { }), 0);
        Assert.False(proxy.TryEnqueueLateCommand(wrongGame));

        var first = new RemoteCommandEnvelope("game-1", "Move", JsonSerializer.SerializeToElement(new { }), 0, "c1");
        var second = new RemoteCommandEnvelope("game-1", "Move", JsonSerializer.SerializeToElement(new { }), 0, "c2");
        Assert.True(proxy.TryEnqueueLateCommand(first));
        Assert.False(proxy.TryEnqueueLateCommand(second)); // переполнение буфера -> отказ без блокировки

        transport.Setup(t => t.TryForwardCommand("srv-b", first)).Returns(false);
        proxy.Execute(); // попытка 1 неуспешна -> сообщение остаётся
        Assert.True(proxy.HasWork);
        Assert.Empty(dropped);

        proxy.Execute(); // попытка 2 == maxRetries -> сообщение сброшено без зависания воркера
        Assert.False(proxy.HasWork);
        Assert.Single(dropped);
        Assert.Same(first, dropped[0]);

        proxy.Close();
        Assert.False(proxy.TryEnqueueLateCommand(second));
    }

    [Fact]
    public async Task Guards_ValidateNullAndInvalidArguments()
    {
        var host = new Mock<IMigrationSourceGameHost>().Object;
        var transport = new Mock<IRemoteMigrationTransport>().Object;

        Assert.Throws<ArgumentNullException>(() => new RemoteGameMigrationCoordinator(null!, transport));
        Assert.Throws<ArgumentNullException>(() => new RemoteGameMigrationCoordinator(host, null!));
        Assert.Throws<ArgumentNullException>(() => new RemoteMigrationTargetReceiver(null!));
        Assert.Throws<ArgumentException>(() => new RemoteGameProxy(" ", "srv-b", transport));
        Assert.Throws<ArgumentException>(() => new RemoteGameProxy("g", " ", transport));
        Assert.Throws<ArgumentNullException>(() => new RemoteGameProxy("g", "srv-b", null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteGameProxy("g", "srv-b", transport, capacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteGameProxy("g", "srv-b", transport, maxRetries: 0));

        var coordinator = new RemoteGameMigrationCoordinator(host, transport);
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.MigrateOutAsync(" ", "srv-b", TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.MigrateOutAsync("g", " ", TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => coordinator.MigrateOutAsync("g", "srv-b", TimeSpan.Zero));
        await Assert.ThrowsAsync<ArgumentException>(() => coordinator.ReconcileIndeterminateAsync(" ", TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => coordinator.ReconcileIndeterminateAsync("op", TimeSpan.Zero));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => coordinator.ReconcileIndeterminateAsync("missing", TimeSpan.FromSeconds(1)));
    }

    private sealed class InMemoryServerNode : IMigrationSourceGameHost
    {
        private readonly object _gate = new();
        private readonly string _serverId;
        private readonly HashSet<string> _localGames;

        public RemoteMigrationTargetReceiver Receiver { get; }
        public RemoteGameMigrationCoordinator Coordinator { get; private set; } = null!;
        public ConcurrentDictionary<string, GameMigrationPackage> ImportedPackages { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, RemoteGameProxy> InstalledProxies { get; } = new(StringComparer.Ordinal);
        public List<RemoteCommandEnvelope> ForwardedCommands { get; } = new();

        public InMemoryServerNode(string serverId, params string[] initialGames)
        {
            _serverId = serverId;
            _localGames = new HashSet<string>(initialGames, StringComparer.Ordinal);
            Receiver = new RemoteMigrationTargetReceiver(pkg =>
            {
                ImportedPackages[pkg.GameId] = pkg;
                return true;
            });
        }

        public void BindTransport(IRemoteMigrationTransport transport)
        {
            Coordinator = new RemoteGameMigrationCoordinator(this, transport);
        }

        public GameMigrationPackage PrepareExport(string gameId, string targetServerId, string operationId)
        {
            lock (_gate)
            {
                _localGames.Remove(gameId);
                return new GameMigrationPackage(operationId, gameId, _serverId, targetServerId, 1, JsonSerializer.SerializeToElement(new { }), []);
            }
        }

        public void ResumeExportedGame(string gameId)
        {
            lock (_gate) _localGames.Add(gameId);
        }

        public void FinalizeExportWithProxy(string gameId, string targetServerId, RemoteGameProxy proxy)
        {
            InstalledProxies[gameId] = proxy;
        }
    }

    private sealed class InMemoryMigrationBus(params InMemoryServerNode[] nodes) : IRemoteMigrationTransport
    {
        private readonly Dictionary<string, InMemoryServerNode> _nodes = new(StringComparer.Ordinal)
        {
            ["srv-a"] = nodes[0],
            ["srv-b"] = nodes[1]
        };

        public async Task<RemoteMigrationAck> SendMigrationAsync(GameMigrationPackage package, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return _nodes[package.TargetServerId].Receiver.Accept(package);
        }

        public async Task<RemoteOperationLookupStatus> QueryStatusAsync(string targetServerId, string operationId, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return _nodes[targetServerId].Receiver.GetStatus(operationId);
        }

        public bool TryForwardCommand(string targetServerId, RemoteCommandEnvelope envelope)
        {
            var node = _nodes[targetServerId];
            if (!node.ImportedPackages.ContainsKey(envelope.GameId)) return false;
            node.ForwardedCommands.Add(envelope);
            return true;
        }
    }
}

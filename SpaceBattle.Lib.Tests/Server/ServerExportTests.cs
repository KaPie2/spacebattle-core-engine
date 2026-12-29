using System.Net;
using System.Net.Http.Json;
using Moq;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Theory]
    [InlineData("")]
    [InlineData("http://example.org")]
    [InlineData("https://user@example.org")]
    [InlineData("https://example.org/?query")]
    [InlineData("https://example.org/#fragment")]
    public void ServerExport_RejectsInvalidPeers(string address)
    {
        var settings = new MigrationOptions { SharedKey = new string('x', 32), Peers = { ["B"] = address } };
        Assert.Throws<ArgumentException>(() => settings.Validate("A"));
    }

    [Fact]
    public void ServerExport_RequiresDistinctIdentitiesKeyAndDeadline()
    {
        var settings = new MigrationOptions { Peers = { ["B"] = "https://example.org" } };
        Assert.Throws<ArgumentException>(() => settings.Validate("A"));
        settings.SharedKey = "short";
        Assert.Throws<ArgumentException>(() => settings.Validate("A"));
        settings.SharedKey = new string('x', 32);
        Assert.Throws<ArgumentException>(() => settings.Validate(""));
        Assert.Throws<ArgumentException>(() => settings.Validate("B"));
        settings.Validate("A");
        settings.TimeoutMilliseconds = 0;
        Assert.Throws<ArgumentException>(() => settings.Validate("A"));
    }

    [Theory]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(OperationCanceledException))]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(System.Text.Json.JsonException))]
    public async Task ServerExport_AmbiguousResponseRequiresDefinitiveStatus(Type error)
    {
        var source = new Mock<IMigrationSourceGameHost>();
        source.Setup(s => s.PrepareExportAsync("g", "B", It.IsAny<string>(), default))
            .ReturnsAsync((string game, string target, string id, CancellationToken _) =>
                new GameMigrationPackage(id, game, "A", target, 1, new([]), 1));
        var transport = new Mock<IRemoteMigrationTransport>();
        transport.Setup(t => t.SendMigrationAsync(It.IsAny<GameMigrationPackage>(), default))
            .ThrowsAsync((Exception)Activator.CreateInstance(error)!);
        var coordinator = new RemoteMigrationCoordinator(source.Object, transport.Object);
        var result = await coordinator.TransferAsync("g", "B", default);
        Assert.Equal(MigrationStatus.Indeterminate, result.Status);
        var id = result.OperationId;
        transport.SetupSequence(t => t.QueryStatusAsync("B", id, default))
            .ThrowsAsync(new IOException()).ReturnsAsync(RemoteOperationLookupStatus.NotFound)
            .ReturnsAsync(RemoteOperationLookupStatus.Rejected);
        for (int i = 0; i < 2; i++)
            Assert.Equal(MigrationStatus.Indeterminate, (await coordinator.ReconcileAsync(id, default)).Status);
        source.Verify(s => s.ResumeExportedGame("g", id), Times.Never);
        for (int i = 0; i < 2; i++)
            Assert.Equal(MigrationStatus.Rejected, (await coordinator.ReconcileAsync(id, default)).Status);
        source.Verify(s => s.ResumeExportedGame("g", id), Times.Once);
    }

    [Fact]
    public async Task ServerExport_HttpDecisionsRemainStableAndOnlyLocalGamesAcceptForwarding()
    {
        var key = new string('x', 32);
        var a = Options();
        a.ServerId = "A";
        var b = Options();
        b.ServerId = "B";
        b.Games[0].Id = "other";
        var settings = new MigrationOptions { SharedKey = key, Peers = { ["A"] = "http://127.0.0.1:1" } };
        await using var target = await RunningServer.Start(b, migration: settings);
        var peers = new MigrationOptions { SharedKey = key, Peers = { ["B"] = target.Client.BaseAddress!.ToString() } };
        await using var source = await RunningServer.Start(a, migration: peers);
        var sender = source.Migration!;
        var receiver = target.Migration!;
        await Assert.ThrowsAsync<ArgumentException>(() => sender.TransferAsync("game-1", "unknown"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => sender.TransferAsync("unknown", "B"));
        using var unauthorized = await source.Client.GetAsync("/internal/transfers");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", key);
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "B"));
        var result = await transfer.Content.ReadFromJsonAsync<MigrationResult>();
        Assert.Equal(MigrationStatus.Completed, result!.Status);
        using var transport = new HttpMigrationTransport(peers, "A");
        Assert.Equal(RemoteOperationLookupStatus.Completed, await transport.QueryStatusAsync("B", result.OperationId, default));
        Assert.Equal(RemoteOperationLookupStatus.NotFound, await transport.QueryStatusAsync("B", "missing", default));
        Assert.Equal(RemoteOperationLookupStatus.Rejected, receiver.Resolve("missing"));
        Assert.Equal(MigrationStatus.Rejected, (await sender.TransferAsync("game-2", "B")).Status);
        Assert.True((await sender.SubmitAsync(Request("game-2"))).Accepted);
        Assert.True((await sender.SubmitAsync(Request("game-1"))).Accepted);
        Assert.Contains("position=[1,2]", await target.NextLog());
        Assert.False((await sender.SubmitAsync(Request() with { ResultChannelId = "local" })).Accepted);
        Assert.False((await sender.SubmitAsync(Request() with { Arguments = default })).Accepted);
        var package = new GameMigrationPackage("new", "new-game", "A", "B", 1, new([]), 1);
        Assert.Equal(RemoteAckStatus.Accepted, receiver.Accept(package).Status);
        Assert.Equal(RemoteAckStatus.AlreadyAccepted, receiver.Accept(package).Status);
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(package with { GameId = "another" }).Status);
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(package with { OperationId = "missing" }).Status);
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(package with
        {
            OperationId = "bad",
            GameId = "bad",
            State = new([new("ship", [0], [1, 2])])
        }).Status);
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(package with
        {
            OperationId = "null",
            GameId = "bad",
            State = new([null!])
        }).Status);
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(package with { OperationId = "alien", SourceServerId = "Z" }).Status);
        receiver.StopAccepting();
        Assert.Equal(RemoteAckStatus.Rejected, receiver.Accept(package with { OperationId = "closed" }).Status);
        Assert.False((await sender.SubmitAsync(Request())).Accepted);
        Assert.False((await receiver.SubmitAsync(Request())).Accepted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => receiver.TransferAsync("game-1", "A"));
    }

    [Fact]
    public async Task ServerExport_ReservesBeforeForwarding_AndReportsExecutionFailureOnOriginalChannel()
    {
        var key = new string('x', 32);
        var a = Options();
        a.ServerId = "A";
        a.ResultCapacity = 1;
        var b = Options();
        b.ServerId = "B";
        b.Games[0].Id = "other";
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var calls = 0;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, SpaceBattle.Lib.ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException();
                throw new InvalidOperationException("private error");
            })
        });
        await using var target = await RunningServer.Start(b, factory, (_, _) => new TestCommand(() => { }),
            migration: new MigrationOptions { SharedKey = key, Peers = { ["A"] = "http://127.0.0.1:1" } });
        await using var source = await RunningServer.Start(a, migration: new MigrationOptions
        {
            SharedKey = key,
            Peers = { ["B"] = target.Client.BaseAddress!.ToString() }
        });
        var (socket, channel) = await ConnectResults(source);
        using var client = socket;
        Assert.Equal(MigrationStatus.Completed, (await source.Migration!.TransferAsync("game-1", "B")).Status);
        var request = Request("game-1", "slow", "Block") with { ResultChannelId = channel };
        try
        {
            using var invalid = await source.Client.PostAsJsonAsync("/commands", request with { ResultChannelId = "gone" });
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
            using var accepted = await source.Client.PostAsJsonAsync("/commands", request);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            await entered.Task.WaitAsync(Timeout);
            using var full = await source.Client.PostAsJsonAsync("/commands", request with { CommandId = "full" });
            Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
            Assert.Equal(SubmissionReasons.ResultChannelFull, (await full.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>())!.Reason);
        }
        finally { release.Set(); }
        var result = await ReadResult(client);
        Assert.Equal("slow", result.CommandId);
        Assert.Equal("failed", result.Status);
        Assert.Equal("execution_failed", result.Error!.Code);
        Assert.Equal(1, calls);
        await CloseResults(client);
    }

    [Fact]
    public async Task ServerExport_UnresolvedTransferBlocksSnapshotAndSecondExport()
    {
        var options = Options();
        var settings = new MigrationOptions { SharedKey = new string('x', 32), Peers = { ["B"] = "http://127.0.0.1:1" } };
        await using var server = await RunningServer.Start(options, migration: settings);
        var migration = server.Migration!;
        var result = await migration.TransferAsync("game-1", "B");
        Assert.Equal(MigrationStatus.Indeterminate, result.Status);
        Assert.Equal(result, await migration.ReconcileAsync(result.OperationId));
        Assert.Equal(result.OperationId, migration.PendingExports()["game-1"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => migration.TransferAsync("game-1", "B"));
        options.SaveSnapshotPath = "unresolved";
        try { Assert.Throws<InvalidOperationException>(migration.EnsureSnapshotSafe); }
        finally { options.SaveSnapshotPath = null; }
        migration.EnsureSnapshotSafe();
    }

    [Fact]
    public async Task ServerExport_DrainsBeforeCapture_CancellationRestoresIntake()
    {
        await using var server = await RunningServer.Start(Options());
        var runtime = server.Runtime;
        Assert.True(runtime.TryGet("game-1", out var receiver));
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var count = 0;
        try
        {
            receiver.Receive(new TestCommand(() =>
            {
                started.Set();
                if (!release.Wait(Timeout)) throw new TimeoutException();
                count++;
            }));
            Assert.True(started.Wait(Timeout));
            using var cancellation = new CancellationTokenSource(Timeout);
            var first = runtime.PauseForExportAsync("game-1", "first", cancellation.Token);
            Assert.False(first.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => receiver.Receive(new TestCommand(() => count++)));
            Assert.Equal(TransferResult.InProgress, await runtime.TransferAsync("game-1", "worker-2"));
            Assert.False(await runtime.TryBalanceAsync(new("game-1", "worker-1", "worker-2")));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            receiver.Receive(new TestCommand(() => count++));
            var second = runtime.PauseForExportAsync("game-1", "second", CancellationToken.None);
            release.Set();
            await second.WaitAsync(Timeout);
            Assert.Equal(2, count);
            Assert.Throws<InvalidOperationException>(() => runtime.FinishExport("game-1", "first", false));
            runtime.FinishExport("game-1", "second", false);
            Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("game-1", "worker-2").WaitAsync(Timeout));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task ServerExport_ImportedGameSurvivesLocalTransferAndSnapshotRestore()
    {
        var path = Path.Combine(Path.GetTempPath(), $"remote-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.ServerId = "receiver";
            options.SaveSnapshotPath = path;
            var settings = new MigrationOptions
            {
                SharedKey = new string('x', 32),
                Peers = { ["sender"] = "http://127.0.0.1:1" }
            };
            await using (var server = await RunningServer.Start(options, handler: (_, error) => throw error, migration: settings))
            {
                var runtime = server.Runtime;
                var migration = server.Migration!;
                var package = new GameMigrationPackage("op", "arrival", "sender", "receiver", 7,
                    new([new("ship-1", [1, 2], [1, 2], 1, 2, 90, 10, 8)]), 1);
                Assert.Equal(RemoteAckStatus.Accepted, migration.Accept(package).Status);
                Assert.Equal(TransferResult.Transferred, await runtime.TransferAsync("arrival", "worker-2").WaitAsync(Timeout));
                Assert.True(runtime.TryGet("game-2", out var crash));
                crash.Receive(new TestCommand(() => throw new InvalidOperationException("fatal")));
                Assert.True(SpinWait.SpinUntil(() => runtime.RecoveredWorkerCount == 1, Timeout));
                Assert.True((await migration.SubmitAsync(Request("arrival") with { Generation = 7 })).Accepted);
                Assert.Contains("fuel=80", await server.NextLog());
                await server.App.StopAsync().WaitAsync(Timeout);
            }
            var restored = Options();
            restored.RestoreSnapshotPath = path;
            await using var next = await RunningServer.Start(restored);
            Assert.Contains(next.Runtime.Workers().Single(w => w.WorkerId == "worker-2").Games, g => g.GameId == "arrival");
            using var response = await next.Client.PostAsJsonAsync("/commands", Request("arrival") with { Generation = 7 });
            response.EnsureSuccessStatusCode();
            Assert.Contains("position=[3,6], fuel=70", await next.NextLog());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ServerExport_SupervisorPreservesPauseAndDoesNotRestoreDepartedGame()
    {
        await using var server = await RunningServer.Start(Options(1), handler: (_, error) => throw error);
        var runtime = server.Runtime;
        Assert.True(runtime.TryGet("game-1", out var receiver));
        Assert.True(runtime.TryGet("game-2", out var crash));
        await runtime.PauseForExportAsync("game-1", "op", CancellationToken.None).WaitAsync(Timeout);
        void FailWorker(int generation)
        {
            crash.Receive(new TestCommand(() => throw new InvalidOperationException("fatal")));
            Assert.True(SpinWait.SpinUntil(() => runtime.RecoveredWorkerCount == generation, Timeout));
        }
        FailWorker(1);
        Assert.Throws<InvalidOperationException>(() => receiver.Receive(new TestCommand(() => { })));
        runtime.FinishExport("game-1", "op", true);
        FailWorker(2);
        Assert.False(runtime.TryGet("game-1", out _));
        Assert.Throws<InvalidOperationException>(() => receiver.Receive(new TestCommand(() => { })));
        await runtime.StopAsync().WaitAsync(Timeout);
        Assert.DoesNotContain("game-1", runtime.StoppedRoutes().Keys);
    }
}

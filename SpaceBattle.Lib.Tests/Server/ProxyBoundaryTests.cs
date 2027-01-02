using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    private static MigrationOptions Peer(string id, string url) => new()
    {
        SharedKey = new string('x', 32),
        LocalMonitor = true,
        Peers = { [id] = url }
    };

    [Fact]
    public async Task OriginalAddressRetainsRoleChecksAndForwardsModeChangesAfterTransfer()
    {
        var a = Options();
        a.ServerId = "A";
        var b = Options();
        b.ServerId = "B";
        b.Games[0].Id = "another";
        await using var target = await RunningServer.Start(b, migration: Peer("A", "http://127.0.0.1:1"));
        const string admin = "local-admin-test-code";
        const string player = "local-player-test-code";
        await using var source = await RunningServer.Start(a, migration: Peer("B", target.Client.BaseAddress!.ToString()), configure: app =>
        {
            app.Configuration["Access:PlayerCode"] = player;
            app.Configuration["Access:AdminCode"] = admin;
            app.MapMonitorAccess();
        });
        var client = source.Client;
        const string path = "/games/game-1/";
        var program = new GameProgramRequestDto(0, [new("Move", Request().Arguments)]);
        client.DefaultRequestHeaders.Add("X-Game-Code", admin);
        foreach (var remote in new[] { false, true })
        {
            if (remote)
            {
                var transfer = await source.Migration!.TransferFromMonitorAsync("game-1", "B");
                Assert.Equal(MigrationStatus.Completed, transfer.Status);
            }
            using var rules = await client.PostAsJsonAsync(path + "rules/validate", new ValidateRulesDslRequestDto("burn_fuel = off"));
            Assert.True((await rules.Content.ReadFromJsonAsync<DslValidationResultDto>())!.Valid);
            using var start = await client.PostAsJsonAsync(path + "start", new StartGameRequestDto("realtime", "manual"));
            Assert.Equal(HttpStatusCode.OK, start.StatusCode);
            using var mode = await client.PostAsJsonAsync(path + "mode", new SetGameModeRequestDto("programmed"));
            Assert.Equal("programmed", (await mode.Content.ReadFromJsonAsync<GameModeViewDto>())!.Name);
            client.DefaultRequestHeaders.Remove("X-Game-Code");
            using var observer = await client.PostAsJsonAsync(path + "program", program);
            Assert.Equal(HttpStatusCode.Forbidden, observer.StatusCode);
            client.DefaultRequestHeaders.Add("X-Game-Code", player);
            using var denied = await client.PostAsync(path + "exit", null);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var stale = await client.PostAsJsonAsync(path + "program", program with { Generation = 99 });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            if (remote)
            {
                using var accepted = await client.PostAsJsonAsync(path + "program", program);
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                Assert.Contains("position=[1,2]", await target.NextLog());
            }
            client.DefaultRequestHeaders.Remove("X-Game-Code");
            client.DefaultRequestHeaders.Add("X-Game-Code", admin);
            using var exit = await client.PostAsync(path + "exit", null);
            Assert.Equal(HttpStatusCode.OK, exit.StatusCode);
            if (!remote)
            {
                using var restart = await client.PostAsJsonAsync(path + "start", new StartGameRequestDto("realtime", "manual"));
                restart.EnsureSuccessStatusCode();
            }
        }
    }

    [Fact]
    public async Task ReceiverChecksEnvelopeAndExportStateBeforeSubmitting()
    {
        var options = Options();
        var peer = Peer("B", "http://127.0.0.1:1");
        await using var server = await RunningServer.Start(options, migration: peer);
        var migration = server.Migration!;
        server.Client.DefaultRequestHeaders.Add("X-Migration-Key", peer.SharedKey);
        async Task Check(ProxySubmission request, string? reason)
        {
            using var response = await server.Client.PostAsJsonAsync("/internal/transfers/play/execute", request);
            response.EnsureSuccessStatusCode();
            var admission = await response.Content.ReadFromJsonAsync<GameProgramResponseDto>();
            Assert.Equal(reason is null, admission!.Accepted);
            Assert.Equal(reason, admission.Reason);
        }
        var valid = new ProxySubmission("game-1", Request(id: "first"), null, false);
        await Check(valid with { GameId = "" }, SubmissionReasons.InvalidArguments);
        await Check(valid with { GameId = "unknown" }, SubmissionReasons.UnknownGame);
        await Check(valid with { GameId = "game-2" }, SubmissionReasons.InvalidArguments);
        await Check(valid with { Command = null }, SubmissionReasons.InvalidArguments);
        await Check(valid with { Program = new(0, []) }, SubmissionReasons.InvalidArguments);
        await Check(valid with { Command = Request() with { Generation = 99 } }, SubmissionReasons.StaleGeneration);
        await migration.PrepareExportAsync("game-1", "B", "pending", default);
        Assert.Equal("B", migration.ExportTarget("game-1"));
        await Check(valid, SubmissionReasons.Migrating);
        await Assert.ThrowsAsync<InvalidOperationException>(() => migration.TransferFromMonitorAsync("game-1", "C"));
        migration.ResumeExportedGame("game-1", "pending");
        Assert.Null(migration.ExportTarget("game-1"));
        await Check(valid, null);
        Assert.Contains("position=[1,2]", await server.NextLog());
        migration.StopAccepting();
        await Check(valid, SubmissionReasons.ServerStopped);
    }

    [Fact]
    public async Task InvalidProgramsAndBusyProxyRejectBeforeNetworkAndReleaseCapacity()
    {
        using var transport = new HttpMigrationTransport(Peer("B", "http://127.0.0.1:1"), "A");
        using var capacity = new SemaphoreSlim(0, 1);
        var proxy = new RemoteGameProxy("game-1", "B", transport, null, capacity, 5000, default);
        var step = new ProgramStepRequestDto("Move", Request().Arguments);
        foreach (var steps in new ProgramStepRequestDto[][] { null!, [], Enumerable.Repeat(step, 51).ToArray() })
            Assert.Equal(SubmissionReasons.InvalidArguments, (await proxy.StartProgramAsync(new(0, steps))).Reason);
        Assert.Equal(429, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await proxy.RequestAsync("state", null, default)).StatusCode);
        Assert.Equal(SubmissionReasons.QueueFull, (await proxy.SubmitAsync(Request())).Reason);
        Assert.Equal(SubmissionReasons.QueueFull, (await proxy.StartProgramAsync(new(0, [step]))).Reason);
        capacity.Release();
        Assert.Equal(SubmissionReasons.ResultChannelUnavailable, (await proxy.StartProgramAsync(new(0, [step], "local"))).Reason);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(502, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await proxy.RequestAsync("state", null, cancelled.Token)).StatusCode);
        Assert.Equal(1, capacity.CurrentCount);
    }

    [Fact]
    public async Task TruncatedAndMismatchedStreamsReleaseReservationsAndNeverReportFalseSuccess()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        var responses = new System.Collections.Concurrent.ConcurrentQueue<string>();
        app.MapPost("/internal/transfers/play/execute", () =>
            responses.TryDequeue(out var body) ? Results.Text(body) : Results.StatusCode(500));
        app.MapPost("/internal/transfers/commands", () => Results.Text("null"));
        app.MapPost("/internal/transfers", () => Results.Text("null"));
        await app.StartAsync();
        using var transport = new HttpMigrationTransport(Peer("B", app.Urls.Single()), "A");
        using var capacity = new SemaphoreSlim(1, 1);
        var channels = new ResultChannelRegistry(capacity: 2);
        var channel = channels.Open();
        var proxy = new RemoteGameProxy("game-1", "B", transport, channels, capacity, 5000, default);
        var command = Request(id: "id") with { ResultChannelId = channel.Id };
        var step = new ProgramStepRequestDto("Move", command.Arguments);
        var program = new GameProgramRequestDto(0, [step, step], channel.Id);
        static string Admission(params string[] ids) => JsonSerializer.Serialize(new GameProgramResponseDto(true, null, ids)) + "\n";
        try
        {
            Assert.Equal(SubmissionReasons.DeliveryUncertain, (await proxy.SubmitAsync(Request())).Reason);
            await Assert.ThrowsAsync<IOException>(() => transport.SendMigrationAsync(new("op", "g", "A", "B", 0, new([]), 1), default));
            Assert.Equal(SubmissionReasons.DeliveryUncertain, (await proxy.SubmitAsync(command)).Reason);
            foreach (var raw in new[] { "", "{", "null", """{"accepted":true}""", Admission("id"), Admission("", "x"), Admission("id", "id") })
            {
                responses.Enqueue(raw);
                var result = await proxy.StartProgramAsync(program);
                Assert.False(result.Accepted);
                Assert.Equal(SubmissionReasons.DeliveryUncertain, result.Reason);
                Assert.Equal(1, capacity.CurrentCount);
                using var one = channels.Reserve(channel.Id);
                using var two = channels.Reserve(channel.Id);
            }
            responses.Enqueue(Admission("other"));
            Assert.Equal(SubmissionReasons.DeliveryUncertain, (await proxy.SubmitAsync(command)).Reason);
            var expected = new CommandResultDto("game-1", 0, "id", "success");
            foreach (var wrong in new[] { expected with { GameId = "other" }, expected with { Generation = 1 },
                expected with { CommandId = "" }, expected with { CommandId = "other" } })
            {
                responses.Enqueue(Admission("id") + JsonSerializer.Serialize(wrong));
                Assert.True((await proxy.SubmitAsync(command)).Accepted);
                var delivered = await channel.Messages.ReadAsync().AsTask().WaitAsync(Timeout);
                Assert.Equal("id", delivered.CommandId);
                Assert.Equal("unknown", delivered.Status);
                Assert.Equal("result_unavailable", delivered.Error!.Code);
                channel.ReleaseSent();
                Assert.True(await capacity.WaitAsync(Timeout));
                capacity.Release();
            }
            responses.Enqueue(Admission("id", "next") + JsonSerializer.Serialize(expected));
            Assert.True((await proxy.StartProgramAsync(program)).Accepted);
            Assert.Equal(expected, await channel.Messages.ReadAsync().AsTask().WaitAsync(Timeout));
            channel.ReleaseSent();
            var missing = await channel.Messages.ReadAsync().AsTask().WaitAsync(Timeout);
            Assert.Equal("next", missing.CommandId);
            Assert.Equal("unknown", missing.Status);
            channel.ReleaseSent();
            Assert.True(await capacity.WaitAsync(Timeout));
            capacity.Release();
            Assert.Empty(responses);
        }
        finally
        {
            channels.Finish(channel);
            await app.StopAsync();
        }
    }
}

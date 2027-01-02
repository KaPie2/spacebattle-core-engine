using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed class RemoteTransferProcessTests
{
    [Fact]
    public async Task MonitorRoles_RestrictCommandsAndAdministration()
    {
        await using var server = await Node.Start("A", new() { ["B"] = "http://127.0.0.1:1" }, true, true);
        var client = server.Client;
        var admin = await client.GetFromJsonAsync<JsonElement>("/monitor/role");
        Assert.Equal("admin", admin.GetProperty("role").GetString());
        using var validation = await client.PostAsJsonAsync("/games/game-1/rules/validate", new { dsl = "rule burn_fuel = on" });
        Assert.Equal(HttpStatusCode.OK, validation.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Game-Code");
        using var state = await client.GetAsync("/games/game-1/state");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        using var denied = await client.PostAsJsonAsync("/commands", Move("game-1", "observer"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var blocked = await client.PostAsJsonAsync("/games/game-1/program", new { steps = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        client.DefaultRequestHeaders.Add("X-Game-Code", "admin");
        var observer = await client.GetFromJsonAsync<JsonElement>("/monitor/role");
        Assert.Equal("observer", observer.GetProperty("role").GetString());
        client.DefaultRequestHeaders.Remove("X-Game-Code");
        client.DefaultRequestHeaders.Add("X-Game-Code", PlayerCode);
        var player = await client.GetFromJsonAsync<JsonElement>("/monitor/role");
        Assert.Equal("player", player.GetProperty("role").GetString());
        using var program = await client.PostAsJsonAsync("/games/game-1/program", new { steps = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, program.StatusCode);
        using var move = await client.PostAsJsonAsync("/commands", Move("game-1", "player"));
        Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        foreach (var path in new[] { "/games/game-1/start", "/games/game-1/exit", "/games/game-1/mode", "/games/game-1/rules/validate", "/monitor/transfer", "/monitor/resolve/unknown" })
        {
            using var forbidden = await client.PostAsJsonAsync(path, new { });
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
    }

    private const string PlayerCode = "test-player-code-1234";
    private const string AdminCode = "test-admin-code-1234";
    private const string Key = "local-test-key-only-0123456789abcdef";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Monitor_UnreachablePeer_LeavesGamePlayable()
    {
        await using var source = await Node.Start("A", new() { ["B"] = "http://127.0.0.1:1" }, true, localMonitor: true);
        source.Client.DefaultRequestHeaders.Add("Origin", source.Url);
        using var response = await source.Client.PostAsJsonAsync("/monitor/transfer", new TransferRequest("game-1", "B"));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty((await source.Client.GetFromJsonAsync<Dictionary<string, string>>("/monitor/pending"))!);
        using var command = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "after-failure"));
        Assert.Equal(HttpStatusCode.Accepted, command.StatusCode);
        await source.WaitFor("commandId=after-failure, position=[1,2]");
    }

    [Fact]
    public async Task Monitor_MissingDelivery_ResumesOnlyAfterReceiverRejectsLatePackage()
    {
        await using var relay = WebApplication.CreateBuilder().Build();
        relay.MapGet("/internal/transfers/{id}", () => Results.Json(RemoteOperationLookupStatus.NotFound));
        relay.MapPost("/internal/transfers", () => Results.StatusCode(504));
        relay.MapPost("/internal/transfers/{id}/resolve", () => Results.Json(RemoteOperationLookupStatus.Rejected));
        relay.Urls.Add("http://127.0.0.1:0");
        await relay.StartAsync();
        await using var source = await Node.Start("A", new() { ["B"] = relay.Urls.Single() }, true, localMonitor: true);
        source.Client.DefaultRequestHeaders.Add("Origin", source.Url);
        using var response = await source.Client.PostAsJsonAsync("/monitor/transfer", new TransferRequest("game-1", "B"));
        Assert.Equal(MigrationStatus.Indeterminate, (await response.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        var pending = await source.Client.GetFromJsonAsync<Dictionary<string, string>>("/monitor/pending");
        using var resolved = await source.Client.PostAsync("/monitor/resolve/" + pending!["game-1"], null);
        Assert.Equal(MigrationStatus.Rejected, (await resolved.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        using var command = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "resumed-monitor"));
        Assert.Equal(HttpStatusCode.Accepted, command.StatusCode);
        await source.WaitFor("commandId=resumed-monitor, position=[1,2]");
    }

    [Fact]
    public async Task LocalMonitor_RequiresSameOrigin_AndMovesGameToSelectedPeer()
    {
        await using var target = await Node.Start("B", new() { ["A"] = "http://127.0.0.1:1" }, false);
        await using var source = await Node.Start("A", new() { ["B"] = target.Url }, true, localMonitor: true);
        var request = new TransferRequest("game-1", "B");
        using var disabled = await target.Client.PostAsJsonAsync("/monitor/transfer", request);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        source.Client.DefaultRequestHeaders.Add("Origin", target.Url);
        using var denied = await source.Client.PostAsJsonAsync("/monitor/transfer", request);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        source.Client.DefaultRequestHeaders.Remove("Origin");
        source.Client.DefaultRequestHeaders.Add("Origin", source.Url);
        using var mode = await source.Client.PostAsJsonAsync("/games/game-1/mode", new SetGameModeRequestDto("programmed", "bot"));
        mode.EnsureSuccessStatusCode();
        using var moved = await source.Client.PostAsJsonAsync("/monitor/transfer", request);
        Assert.Equal(MigrationStatus.Completed, (await moved.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        var state = await target.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
        Assert.Equal("programmed", state.GetProperty("mode").GetProperty("name").GetString());
        Assert.Equal("bot", state.GetProperty("mode").GetProperty("opponent").GetString());
        await AssertOnlyProxy(source);
        var oldAddress = await source.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
        Assert.Equal("B", oldAddress.GetProperty("serverId").GetString());
        using var command = await target.Client.PostAsJsonAsync("/commands", Move("game-1", "after-monitor"));
        Assert.Equal(HttpStatusCode.Accepted, command.StatusCode);
        await target.WaitFor("commandId=after-monitor, position=[1,2]");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Monitor_RecoversLostReplyOrLostPackage_WithSameOperation(bool delivered, bool loseLookup)
    {
        await using var relay = WebApplication.CreateBuilder().Build();
        await using var target = await Node.Start("B", new() { ["A"] = "http://127.0.0.1:1" }, false);
        target.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        var sends = new ConcurrentQueue<string>();
        var lookupFailures = loseLookup ? 1 : 0;
        relay.MapGet("/internal/transfers/{id}", async (string id) =>
        {
            if (sends.Contains(id) && Interlocked.Exchange(ref lookupFailures, 0) == 1) return Results.StatusCode(504);
            return Results.Json(await target.Client.GetFromJsonAsync<RemoteOperationLookupStatus>($"/internal/transfers/{id}"));
        });
        relay.MapPost("/internal/transfers", async (GameMigrationPackage package) =>
        {
            sends.Enqueue(package.OperationId);
            if (!delivered && sends.Count == 1) return Results.StatusCode(504);
            using var response = await target.Client.PostAsJsonAsync("/internal/transfers", package);
            response.EnsureSuccessStatusCode();
            if (delivered) return Results.StatusCode(504);
            return Results.Json(await response.Content.ReadFromJsonAsync<RemoteMigrationAck>());
        });
        relay.Urls.Add("http://127.0.0.1:0");
        await relay.StartAsync();
        await using var source = await Node.Start("A", new() { ["B"] = relay.Urls.Single() }, true, localMonitor: true);
        source.Client.DefaultRequestHeaders.Add("Origin", source.Url);
        using var response = await source.Client.PostAsJsonAsync("/monitor/transfer", new TransferRequest("game-1", "B"));
        var result = await response.Content.ReadFromJsonAsync<MigrationResult>();
        if (loseLookup)
        {
            Assert.Equal(MigrationStatus.Indeterminate, result!.Status);
            var paused = await source.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
            Assert.Equal("B", paused.GetProperty("exportTarget").GetString());
            using var change = await source.Client.PostAsJsonAsync("/games/game-1/mode", new SetGameModeRequestDto("realtime"));
            Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
            using var retry = await source.Client.PostAsJsonAsync("/monitor/transfer", new TransferRequest("game-1", "B"));
            result = await retry.Content.ReadFromJsonAsync<MigrationResult>();
        }
        Assert.Equal(MigrationStatus.Completed, result!.Status);
        Assert.Equal(delivered ? 1 : 2, sends.Count);
        Assert.All(sends, id => Assert.Equal(result.OperationId, id));
        await AssertOnlyProxy(source);
        using var move = await target.Client.PostAsJsonAsync("/commands", Move("game-1", "recovered"));
        Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        await target.WaitFor("commandId=recovered, position=[1,2]");
    }

    [Fact]
    public async Task TwoProcesses_TransferState_ForwardLateCommands_RejectDuplicatesAndLateActivation()
    {
        // Lose the return ACK for game-1 after the receiving process commits.
        await using var relay = WebApplication.CreateBuilder().Build();
        Node? receiver = null;
        var oppositeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        relay.MapPost("/internal/transfers", async (GameMigrationPackage package) =>
        {
            if (package.GameId == "game-3")
            {
                oppositeStarted.SetResult();
                await allowDelivery.Task.WaitAsync(Timeout);
            }
            using var accepted = await receiver!.Client.PostAsJsonAsync("/internal/transfers", package);
            accepted.EnsureSuccessStatusCode();
            if (package.GameId == "game-1") return Results.StatusCode(504);
            return Results.Json(await accepted.Content.ReadFromJsonAsync<RemoteMigrationAck>());
        });
        relay.MapGet("/internal/transfers/{id}", async (string id) =>
        {
            using var decision = await receiver!.Client.GetAsync($"/internal/transfers/{id}");
            return Results.Json(await decision.Content.ReadFromJsonAsync<RemoteOperationLookupStatus>());
        });
        relay.Urls.Add("http://127.0.0.1:0");
        await relay.StartAsync();
        await using var target = await Node.Start("target", new Dictionary<string, string> { ["source"] = relay.Urls.Single() }, false);
        await using var source = await Node.Start("source", new Dictionary<string, string> { ["target"] = target.Url }, true);
        receiver = source;
        var client = await HttpServerTests.ConnectResults(new UriBuilder(source.Url) { Scheme = "ws", Path = "/ws/results" }.Uri);
        using var originalSocket = client.Socket;
        Assert.NotEqual(source.ProcessId, target.ProcessId);
        using var unauthorized = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "target"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        target.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        using var first = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "before"));
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await source.WaitFor("commandId=before, position=[1,2]");
        var opposite = target.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-3", "source"));
        await oppositeStarted.Task.WaitAsync(Timeout);
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "target"));
        allowDelivery.SetResult();
        using var inbound = await opposite;
        Assert.Equal(MigrationStatus.Completed, (await inbound.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        using var received = await source.Client.PostAsJsonAsync("/commands", Move("game-3", "incoming"));
        Assert.Equal(HttpStatusCode.Accepted, received.StatusCode);
        await source.WaitFor("commandId=incoming, position=[2,3]");
        var incoming = await source.Client.GetFromJsonAsync<JsonElement>("/games/game-3/state");
        Assert.Equal(45, incoming.GetProperty("ships")[0].GetProperty("health").GetInt32());
        Assert.Equal(120, incoming.GetProperty("ships")[0].GetProperty("maxHealth").GetInt32());
        transfer.EnsureSuccessStatusCode();
        var result = await transfer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", result.GetProperty("status").GetString());
        var operation = result.GetProperty("operationId").GetString()!;

        await AssertOnlyProxy(source);
        var state = await target.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
        Assert.Equal(90, state.GetProperty("ships")[0].GetProperty("fuelLevel").GetInt32());
        using var stale = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "stale") with { Generation = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var channel = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "ws") with { ResultChannelId = "local" });
        Assert.Equal(HttpStatusCode.Conflict, channel.StatusCode);
        using var late = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "late") with { ResultChannelId = client.Channel });
        Assert.Equal(HttpStatusCode.Accepted, late.StatusCode);
        Assert.Equal("late", (await HttpServerTests.ReadResult(originalSocket)).CommandId);
        await target.WaitFor("commandId=late, position=[2,4], fuel=80");
        Assert.DoesNotContain(source.Logs, line => line.Contains("commandId=late,"));
        using var duplicate = await target.Client.PostAsJsonAsync("/internal/transfers", Package(operation));
        Assert.Equal(RemoteAckStatus.AlreadyAccepted, (await duplicate.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);
        using var altered = await target.Client.PostAsJsonAsync("/internal/transfers", Package(operation) with { GameId = "other-game" });
        Assert.Equal(RemoteAckStatus.Rejected, (await altered.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);
        using var direct = await target.Client.PostAsJsonAsync("/commands", Move("game-1", "direct"));
        Assert.Equal(HttpStatusCode.Accepted, direct.StatusCode);
        await target.WaitFor("commandId=direct, position=[3,6], fuel=70");

        using var rotate = await target.Client.PostAsJsonAsync("/commands", Move("game-1", "turn") with { Command = "Rotate" });
        Assert.Equal(HttpStatusCode.Accepted, rotate.StatusCode);
        await target.WaitFor("commandId=turn, angle=[3,8]");
        using var back = await target.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "source"));
        var pending = await back.Content.ReadFromJsonAsync<MigrationResult>();
        Assert.Equal(MigrationStatus.Indeterminate, pending!.Status);
        var exports = await target.Client.GetFromJsonAsync<Dictionary<string, string>>("/internal/transfers");
        Assert.Equal(pending.OperationId, exports!["game-1"]);
        using var blocked = await target.Client.PostAsJsonAsync("/commands", Move("game-1", "blocked"));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        for (var i = 0; i < 2; i++)
        {
            using var retry = await target.Client.PostAsync($"/internal/transfers/{pending.OperationId}/reconcile", null);
            Assert.Equal(MigrationStatus.Completed, (await retry.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        }
        using var returned = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "returned") with { ResultChannelId = client.Channel });
        Assert.Equal(HttpStatusCode.Accepted, returned.StatusCode);
        Assert.Equal("returned", (await HttpServerTests.ReadResult(originalSocket)).CommandId);
        await source.WaitFor("commandId=returned, position=[4,8], fuel=60");
        using var invalid = await target.Client.PostAsJsonAsync("/internal/transfers",
            Package("invalid") with { State = new([new("bad", [0], [1, 2])]) });
        Assert.Equal(RemoteAckStatus.Rejected, (await invalid.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);

        // The target already owns game-2: refusal must resume the source's game.
        using var selectMode = await source.Client.PostAsJsonAsync("/games/game-2/mode", new SetGameModeRequestDto("programmed", "bot"));
        selectMode.EnsureSuccessStatusCode();
        using var refused = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-2", "target"));
        Assert.Equal("Rejected", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        var local = await source.Client.GetFromJsonAsync<JsonElement>("/games/game-2/state");
        Assert.Equal("programmed", local.GetProperty("mode").GetProperty("name").GetString());
        Assert.Equal("bot", local.GetProperty("mode").GetProperty("opponent").GetString());
        using var resumed = await source.Client.PostAsJsonAsync("/commands", Move("game-2", "resumed"));
        Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
        await source.WaitFor("commandId=resumed, position=[12,11]");

        // A terminal negative answer excludes a delayed request creating a second owner.
        var missing = Guid.NewGuid().ToString("N");
        Assert.Equal(RemoteOperationLookupStatus.NotFound,
            await target.Client.GetFromJsonAsync<RemoteOperationLookupStatus>($"/internal/transfers/{missing}"));
        using var resolve = await target.Client.PostAsync($"/internal/transfers/{missing}/resolve", null);
        Assert.Equal(RemoteOperationLookupStatus.Rejected, await resolve.Content.ReadFromJsonAsync<RemoteOperationLookupStatus>());
        using var delayed = await target.Client.PostAsJsonAsync("/internal/transfers", Package(missing) with { GameId = "delayed" });
        Assert.Equal(RemoteAckStatus.Rejected, (await delayed.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);
    }

    [Fact]
    public async Task UnreachablePeer_LeavesGamePaused_WhileOtherGamesContinue()
    {
        await using var source = await Node.Start("source", new Dictionary<string, string> { ["target"] = "http://127.0.0.1:1" }, true);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "target"));
        var result = await transfer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Indeterminate", result.GetProperty("status").GetString());
        using var paused = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "paused"));
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        using var unaffected = await source.Client.PostAsJsonAsync("/commands", Move("game-2", "unaffected"));
        Assert.Equal(HttpStatusCode.Accepted, unaffected.StatusCode);
        await source.WaitFor("commandId=unaffected, position=[12,11]");
        var operation = result.GetProperty("operationId").GetString();
        using var reconcile = await source.Client.PostAsync($"/internal/transfers/{operation}/reconcile", null);
        Assert.Equal("Indeterminate", (await reconcile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task OriginalSockets_GameAndResultsFollowOwner_WithoutReconnect()
    {
        await using var target = await Node.Start("B", new() { ["A"] = "http://127.0.0.1:1" }, false);
        await using var source = await Node.Start("A", new() { ["B"] = target.Url }, true);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        var uri = new UriBuilder(source.Url) { Scheme = "ws", Path = "/ws/results" }.Uri;
        var first = await HttpServerTests.ConnectResults(uri);
        using var one = first.Socket;
        var second = await HttpServerTests.ConnectResults(uri);
        using var two = second.Socket;
        using var initial = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "before") with { ResultChannelId = first.Channel });
        Assert.Equal("before", (await HttpServerTests.ReadResult(one)).CommandId);
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "B"));
        Assert.Equal(MigrationStatus.Completed, (await transfer.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        await AssertOnlyProxy(source);
        using var unauthenticated = await target.Client.GetAsync("/internal/transfers/play/game-1/state");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using var player = new HttpClient { BaseAddress = source.Client.BaseAddress, Timeout = Timeout };
        player.DefaultRequestHeaders.Add("X-Game-Code", PlayerCode);
        using var forbidden = await player.PostAsync("/games/game-1/exit", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var request = Move("game-1", "same-id") with { ResultChannelId = first.Channel };
        using var stale = await source.Client.PostAsJsonAsync("/commands", request with { Generation = 99 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var move = await player.PostAsJsonAsync("/commands", request);
        using var rotate = await source.Client.PostAsJsonAsync("/commands", request with { Command = "Rotate", ResultChannelId = second.Channel });
        Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, rotate.StatusCode);
        foreach (var socket in new[] { one, two })
        {
            var result = await HttpServerTests.ReadResult(socket);
            Assert.Equal("same-id", result.CommandId);
            Assert.Equal("succeeded", result.Status);
        }
        await target.WaitFor("commandId=same-id, position=[2,4]");
        var state = await source.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");
        Assert.Equal("B", state.GetProperty("serverId").GetString());
        Assert.DoesNotContain(source.Logs, line => line.Contains("commandId=same-id,"));

        using var mode = await source.Client.PostAsJsonAsync("/games/game-1/mode", new SetGameModeRequestDto("programmed"));
        mode.EnsureSuccessStatusCode();
        var step = new ProgramStepRequestDto("Move", request.Arguments);
        using var program = await player.PostAsJsonAsync("/games/game-1/program",
            new GameProgramRequestDto(0, [step, step], second.Channel));
        Assert.Equal(HttpStatusCode.Accepted, program.StatusCode);
        var ids = (await program.Content.ReadFromJsonAsync<GameProgramResponseDto>())!.CommandIds!;
        Assert.Equal(2, ids.Count);
        foreach (var id in ids) Assert.Equal(id, (await HttpServerTests.ReadResult(two)).CommandId);
        using var exit = await source.Client.PostAsync("/games/game-1/exit", null);
        exit.EnsureSuccessStatusCode();
        using var restart = await source.Client.PostAsJsonAsync("/games/game-1/start", new StartGameRequestDto("realtime", "manual"));
        restart.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task OriginalSocket_LostResultIsUnknown_LostAdmissionIs502_NeitherIsRetried()
    {
        await using var relay = WebApplication.CreateBuilder().Build();
        relay.MapPost("/internal/transfers", (GameMigrationPackage package) =>
            Results.Json(new RemoteMigrationAck(package.OperationId, RemoteAckStatus.Accepted)));
        var sends = new ConcurrentQueue<JsonElement>();
        relay.MapPost("/internal/transfers/play/execute", (JsonElement body) =>
        {
            sends.Enqueue(body);
            return sends.Count == 1
                ? Results.Text("{\"accepted\":true,\"commandIds\":[\"no-result\"]}\n")
                : Results.StatusCode(504);
        });
        relay.Urls.Add("http://127.0.0.1:0");
        await relay.StartAsync();
        await using var source = await Node.Start("A", new() { ["B"] = relay.Urls.Single() }, true);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        var client = await HttpServerTests.ConnectResults(new UriBuilder(source.Url) { Scheme = "ws", Path = "/ws/results" }.Uri);
        using var socket = client.Socket;
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "B"));
        Assert.Equal(MigrationStatus.Completed, (await transfer.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        var request = Move("game-1", "no-result") with { ResultChannelId = client.Channel };
        using var accepted = await source.Client.PostAsJsonAsync("/commands", request);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var result = await HttpServerTests.ReadResult(socket);
        Assert.Equal("unknown", result.Status);
        Assert.Equal("no-result", result.CommandId);
        using var missing = await source.Client.PostAsJsonAsync("/commands", request with { CommandId = "no-ack" });
        Assert.Equal(HttpStatusCode.BadGateway, missing.StatusCode);
        Assert.Equal(2, sends.Count);
        Assert.All(sends, payload => Assert.DoesNotContain(client.Channel, payload.GetRawText()));
    }

    [Fact]
    public async Task LaptopDemo_HttpsRoundTrip_BothPlayersKeepSockets_OfflineTargetLeavesOwnerPlayable()
    {
        await using var a = Node.StartLaptop("A", "127.0.0.2");
        await using var b = Node.StartLaptop("B", "127.0.0.3");
        await Task.WhenAll(a.PairWith(b), b.PairWith(a));
        using var start = await a.Client.PostAsJsonAsync("/games/game-1/start", new StartGameRequestDto("realtime", "manual"));
        start.EnsureSuccessStatusCode();
        var generation = (await State(a)).GetProperty("generation").GetInt64();
        var first = await HttpServerTests.ConnectResults(new UriBuilder(a.Url) { Scheme = "ws", Path = "/ws/results" }.Uri);
        using var socketA = first.Socket;
        var second = await HttpServerTests.ConnectResults(new UriBuilder(b.Url) { Scheme = "ws", Path = "/ws/results" }.Uri);
        using var socketB = second.Socket;

        Task MoveA() => Play(a, first, "ship-1", generation);
        Task MoveB() => Play(b, second, "ship-2", generation);
        await MoveA();
        await Transfer(a, "B");
        await Check(b, a, "B", 1, 0);
        await Task.WhenAll(MoveA(), MoveB());
        await Check(b, a, "B", 2, 1);
        await Transfer(b, "A");
        await Check(a, b, "A", 2, 1);
        await Task.WhenAll(MoveA(), MoveB());
        await Check(a, b, "A", 3, 2);

        await b.StopAsync();
        using var failed = await a.Client.PostAsJsonAsync("/monitor/transfer", new TransferRequest("game-1", "B"));
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        await MoveA();
        var current = await State(a);
        Assert.True(current.GetProperty("accepting").GetBoolean());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("exportTarget").ValueKind);
        CheckShip(current, "ship-1", 4, 12, 0);

        static Task<JsonElement> State(Node node) => node.Client.GetFromJsonAsync<JsonElement>("/games/game-1/state");

        async Task Check(Node owner, Node proxy, string id, int movesA, int movesB)
        {
            await AssertOnlyProxy(proxy);
            var local = await owner.Client.GetFromJsonAsync<JsonElement[]>("/games");
            Assert.Single(local!, game => game.GetProperty("gameId").GetString() == "game-1");
            foreach (var node in new[] { owner, proxy })
            {
                var view = await State(node);
                Assert.Equal(id, view.GetProperty("serverId").GetString());
                Assert.Equal(generation, view.GetProperty("generation").GetInt64());
                var mode = view.GetProperty("mode");
                Assert.Equal("realtime", mode.GetProperty("name").GetString());
                Assert.Equal("manual", mode.GetProperty("opponent").GetString());
                CheckShip(view, "ship-1", movesA, 3 * movesA, 0);
                CheckShip(view, "ship-2", movesB, 12 - 3 * movesB, 8);
            }
        }

        static void CheckShip(JsonElement view, string id, int moves, int x, int y)
        {
            var ship = Assert.Single(view.GetProperty("ships").EnumerateArray(), item => item.GetProperty("id").GetString() == id);
            Assert.Equal(new[] { x, y }, ship.GetProperty("position").Deserialize<int[]>());
            Assert.Equal(100 - moves, ship.GetProperty("fuelLevel").GetInt32());
        }

        static async Task Transfer(Node source, string destination)
        {
            using var response = await source.Client.PostAsJsonAsync("/monitor/transfer", new TransferRequest("game-1", destination));
            response.EnsureSuccessStatusCode();
            Assert.Equal(MigrationStatus.Completed, (await response.Content.ReadFromJsonAsync<MigrationResult>())!.Status);
        }

        static async Task Play(Node node, (ClientWebSocket Socket, string Channel) player, string objectId, long generation)
        {
            var id = Guid.NewGuid().ToString("N");
            var move = new CommandRequestDto("game-1", "Move", JsonSerializer.SerializeToElement(new { objectId }),
                generation, id, player.Channel);
            using var response = await node.Client.PostAsJsonAsync("/commands", move);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.True((await response.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>())!.Accepted);
            var result = await HttpServerTests.ReadResult(player.Socket);
            Assert.Equal("game-1", result.GameId);
            Assert.Equal(generation, result.Generation);
            Assert.Equal(id, result.CommandId);
            Assert.Equal("succeeded", result.Status);
        }
    }

    private static async Task AssertOnlyProxy(Node source)
    {
        var local = await source.Client.GetFromJsonAsync<JsonElement[]>("/games");
        Assert.DoesNotContain(local!, game => game.GetProperty("gameId").GetString() == "game-1");
        var visible = await source.Client.GetFromJsonAsync<JsonElement[]>("/games?includeProxies=true");
        var proxy = Assert.Single(visible!, game => game.GetProperty("gameId").GetString() == "game-1");
        Assert.True(proxy.GetProperty("proxied").GetBoolean());
    }

    private static CommandRequestDto Move(string game, string id) =>
        new(game, "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, id);
    private static GameMigrationPackage Package(string operation) => new(operation, "game-1", "source", "target", 0,
        new GameStateSnapshotDto([new("ship-1", [1, 2], [1, 2], 1, 2, 90, 10, 8)], []), 1,
        InitialObjects: [new("ship-1", [0, 0], [1, 2], 1, 2, 100, 10, 8, 100, 100)]);

    private sealed class Node : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly string _directory;
        private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Logs { get; } = new();
        public HttpClient Client { get; } = new() { Timeout = Timeout };
        public string Url { get; private set; } = "";
        public int ProcessId => _process.Id;
        private readonly TaskCompletionSource<string> _code = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Node(string? role = null, string? ip = null)
        {
            _directory = Path.Combine(Path.GetTempPath(), "spacebattle-peer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = _directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = role is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.Environment["Access__PlayerCode"] = PlayerCode;
            start.Environment["Access__AdminCode"] = AdminCode;
            start.ArgumentList.Add(typeof(ServerApplication).Assembly.Location);
            if (role is not null)
            {
                start.ArgumentList.Add("--DemoRole");
                start.ArgumentList.Add(role);
                start.ArgumentList.Add("--DemoIp");
                start.ArgumentList.Add(ip!);
            }
            _process = new Process { StartInfo = start, EnableRaisingEvents = true };
            _process.OutputDataReceived += (_, args) => Read(args.Data);
            _process.ErrorDataReceived += (_, args) => Read(args.Data);
            _process.Exited += (_, _) =>
            {
                var error = new InvalidOperationException(string.Join("\n", Logs));
                if (role is not null) _code.TrySetException(error);
                _ready.TrySetException(error);
            };
        }

        private void WriteSettings(string serverId, Dictionary<string, string> peers, bool source, bool localMonitor)
        {
            var games = new List<GameOptions>();
            if (source) games.Add(new() { Id = "game-1", Objects = [new() { Id = "ship-1", Position = [0, 0], Velocity = [1, 2], Direction = [1, 8], AngleVelocity = [2, 8], FuelLevel = 100, FuelConsumption = 10 }] });
            if (!source) games.Add(new() { Id = "game-3", Objects = [new() { Id = "ship-1", Position = [1, 1], Velocity = [1, 2], Health = 45, MaxHealth = 120 }] });
            games.Add(new() { Id = "game-2", Objects = [new() { Id = "ship-1", Position = [10, 10], Velocity = [2, 1] }] });
            File.WriteAllText(Path.Combine(_directory, "appsettings.json"), JsonSerializer.Serialize(new
            {
                Urls = "http://127.0.0.1:0",
                GameServer = new GameServerOptions { ServerId = serverId, WorkerCount = 2, Games = games },
                Migration = new MigrationOptions { SharedKey = Key, Peers = peers, TimeoutMilliseconds = 5000, LocalMonitor = localMonitor }
            }));
        }
        private void Read(string? line)
        {
            if (line is null) return;
            // Pairing codes contain the temporary key. Keep them out of failure logs.
            if (line.StartsWith("A|", StringComparison.Ordinal) || line.StartsWith("B|", StringComparison.Ordinal))
            {
                _code.TrySetResult(line);
                return;
            }
            Logs.Enqueue(line);
            const string prefix = "Now listening on: ";
            int index = line.IndexOf(prefix, StringComparison.Ordinal);
            if (index >= 0 && line[(index + prefix.Length)..].StartsWith("http://", StringComparison.Ordinal))
                _ready.TrySetResult(line[(index + prefix.Length)..].Trim());
        }
        private void Launch()
        {
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }
        private async Task Connect()
        {
            Url = await _ready.Task.WaitAsync(Timeout);
            Client.BaseAddress = new Uri(Url);
            Client.DefaultRequestHeaders.Add("X-Game-Code", AdminCode);
        }
        public static Node StartLaptop(string role, string ip)
        {
            var node = new Node(role, ip);
            foreach (var file in new[] { "appsettings.json", "rules.txt" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(node._directory, file));
            node.Launch();
            return node;
        }
        public async Task PairWith(Node peer)
        {
            var code = await peer._code.Task.WaitAsync(Timeout);
            await _process.StandardInput.WriteLineAsync(code);
            await Connect();
            Client.DefaultRequestHeaders.Add("Origin", Url);
        }
        public static async Task<Node> Start(string id, Dictionary<string, string> peers, bool source, bool localMonitor = false)
        {
            var node = new Node();
            node.WriteSettings(id, peers, source, localMonitor);
            try
            {
                node.Launch();
                await node.Connect();
                return node;
            }
            catch { await node.DisposeAsync(); throw; }
        }
        public async Task WaitFor(string text)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            while (!Logs.Any(line => line.Contains(text, StringComparison.Ordinal)))
            {
                if (_process.HasExited) throw new InvalidOperationException(string.Join("\n", Logs));
                try { await Task.Delay(20, timeout.Token); }
                catch (OperationCanceledException) { throw new TimeoutException(text + "\n" + string.Join("\n", Logs)); }
            }
        }
        public async Task StopAsync()
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync().WaitAsync(Timeout);
        }
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await StopAsync();
            _process.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
}

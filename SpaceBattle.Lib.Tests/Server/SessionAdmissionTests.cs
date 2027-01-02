using System.Net;
using System.Net.Http.Json;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    private const string GamePath = "/games/game-1/";

    [Theory]
    [InlineData("start", false)]
    [InlineData("exit", false)]
    [InlineData("mode", false)]
    [InlineData("start", true)]
    [InlineData("exit", true)]
    public async Task SessionAdmission_ChangeWaitsForOwner(string operation, bool remote)
    {
        var a = Options();
        a.ServerId = "A";
        var b = Options();
        b.ServerId = "B";
        b.Games[0].Id = "another";
        await using var target = await RunningServer.Start(b, migration: Peer("A", "http://127.0.0.1:1"));
        await using var source = await RunningServer.Start(a, migration: Peer("B", target.Client.BaseAddress!.ToString()));
        if (remote)
            Assert.Equal(MigrationStatus.Completed, (await source.Migration!.TransferFromMonitorAsync("game-1", "B")).Status);
        var owner = remote ? target : source;
        var client = source.Client;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(owner.Runtime.TryGet("game-1", out var receiver));
        receiver.Receive(new TestCommand(() =>
        {
            entered.SetResult();
            if (!release.Wait(Timeout)) throw new TimeoutException();
        }));
        try
        {
            await entered.Task.WaitAsync(Timeout);
            using var old = await client.PostAsJsonAsync("/commands", Request(id: "old"));
            Assert.Equal(HttpStatusCode.Accepted, old.StatusCode);
            var pending = operation switch
            {
                "start" => client.PostAsJsonAsync(GamePath + operation,
                    new StartGameRequestDto("realtime", "manual", new(AllowedCommands: ["Rotate"]))),
                "mode" => client.PostAsJsonAsync(GamePath + operation, new SetGameModeRequestDto("programmed")),
                _ => client.PostAsync(GamePath + operation, null)
            };
            Assert.True(SpinWait.SpinUntil(() => owner.Runtime.IsChanging("game-1"), Timeout));
            Assert.False(pending.IsCompleted);
            using var concurrent = await owner.Client.PostAsJsonAsync("/commands", Request(id: "late"));
            Assert.Equal(HttpStatusCode.Conflict, concurrent.StatusCode);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                owner.Migration!.PrepareExportAsync("game-1", remote ? "A" : "B", "pending", default));
            release.Set();
            using var done = await pending.WaitAsync(Timeout);
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            Assert.Contains("position=[1,2]", await owner.NextLog());
            Assert.False(owner.Runtime.IsChanging("game-1"));
            if (operation == "start")
            {
                using var denied = await client.PostAsJsonAsync("/commands", Request());
                Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
                if (!remote)
                {
                    await owner.App.StopAsync();
                    Assert.Equal(new NVector(0, 0), owner.ReadPosition("game-1"));
                }
            }
        }
        finally { release.Set(); }
    }

    private static GameProgramRequestDto Moves(int count, string channel) =>
        new(0, Enumerable.Repeat(new ProgramStepRequestDto("Move", Request().Arguments), count).ToArray(), channel);

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task SessionAdmission_AllSlotsOrNoPrefix(int capacity, int results)
    {
        var options = Options();
        options.QueueCapacity = capacity;
        options.ResultCapacity = results;
        await using var server = await RunningServer.Start(options);
        using var mode = await server.Client.PostAsJsonAsync(GamePath + "mode", new SetGameModeRequestDto("programmed"));
        Assert.Equal(HttpStatusCode.OK, mode.StatusCode);
        var channel = server.Results.Open();
        try
        {
            using var missing = await server.Client.PostAsJsonAsync(GamePath + "program", Moves(1, "absent"));
            Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
            using var full = await server.Client.PostAsJsonAsync(GamePath + "program", Moves(2, channel.Id));
            Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
            Assert.Empty((await full.Content.ReadFromJsonAsync<GameProgramResponseDto>())!.CommandIds!);
            using var ok = await server.Client.PostAsJsonAsync(GamePath + "program", Moves(1, channel.Id));
            Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
            var result = await NextStep(channel);
            Assert.Equal(Assert.Single((await ok.Content.ReadFromJsonAsync<GameProgramResponseDto>())!.CommandIds!), result.CommandId);
            Assert.Equal("succeeded", result.Status);
        }
        finally { server.Results.Finish(channel); }
        await server.App.StopAsync();
        Assert.Equal(new NVector(1, 2), server.ReadPosition("game-1"));
    }

    private static async Task<CommandResultDto> NextStep(ResultChannel channel)
    {
        var result = await channel.Messages.ReadAsync().AsTask().WaitAsync(Timeout);
        channel.ReleaseSent();
        return result;
    }

    [Theory]
    [InlineData("continue")]
    [InlineData("exit")]
    [InlineData("stop")]
    public async Task SessionAdmission_InvalidRestartPreservesProgramAndReservations(string action)
    {
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = Options();
        options.QueueCapacity = 3;
        await using var server = await RunningServer.Start(options, migration: Peer("B", "http://127.0.0.1:1"));
        server.Modes.DelayStep = token => resume.Task.WaitAsync(token);
        using var mode = await server.Client.PostAsJsonAsync(GamePath + "mode", new SetGameModeRequestDto("programmed"));
        var channel = server.Results.Open();
        try
        {
            using var accepted = await server.Client.PostAsJsonAsync(GamePath + "program", Moves(3, channel.Id));
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var ids = (await accepted.Content.ReadFromJsonAsync<GameProgramResponseDto>())!.CommandIds!;
            Assert.Equal(3, ids.Count);
            Assert.Equal(ids[0], (await NextStep(channel)).CommandId);
            using var bad = await server.Client.PostAsJsonAsync(GamePath + "start", new StartGameRequestDto(Rules: new(MaxStep: 0)));
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            Assert.Equal(new GameModeViewDto("programmed", "manual", true), server.Modes.ReadMode("game-1"));
            using var duplicate = await server.Client.PostAsJsonAsync(GamePath + "program", Moves(1, channel.Id));
            Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                server.Migration!.PrepareExportAsync("game-1", "B", "pending", default));
            Assert.Equal(TransferResult.Transferred, await server.Runtime.TransferAsync("game-1", "worker-2").WaitAsync(Timeout));
            Assert.Equal(2, server.Runtime.Workers().Single(w => w.WorkerId == "worker-2").Pending);
            if (action == "continue") resume.SetResult();
            else if (action == "stop") server.Migration!.StopAccepting();
            else
            {
                using var exit = await server.Client.PostAsync(GamePath + "exit", null);
                Assert.Equal(HttpStatusCode.OK, exit.StatusCode);
            }
            foreach (var id in ids.Skip(1))
            {
                var result = await NextStep(channel);
                Assert.Equal(id, result.CommandId);
                if (action == "continue") Assert.Equal("succeeded", result.Status);
                else Assert.Equal("program_cancelled", result.Error!.Code);
            }
            Assert.True(SpinWait.SpinUntil(() => server.Runtime.Workers().All(w => w.Pending == 0), Timeout));
            if (action == "continue")
            {
                using var restart = await server.Client.PostAsJsonAsync(GamePath + "start", new StartGameRequestDto("realtime", "manual"));
                Assert.Equal(HttpStatusCode.OK, restart.StatusCode);
            }
        }
        finally
        {
            resume.TrySetResult();
            server.Results.Finish(channel);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionAdmission_CancellationReachesOriginalChannel(bool remote)
    {
        var a = Options();
        a.ServerId = "A";
        var b = Options();
        b.ServerId = "B";
        b.Games[0].Id = "another";
        await using var target = await RunningServer.Start(b, migration: Peer("A", "http://127.0.0.1:1"));
        await using var source = await RunningServer.Start(a, migration: remote ? Peer("B", target.Client.BaseAddress!.ToString()) : null);
        var owner = remote ? target : source;
        owner.Modes.DelayStep = token => Task.Delay(System.Threading.Timeout.Infinite, token);
        if (remote)
            Assert.Equal(MigrationStatus.Completed, (await source.Migration!.TransferFromMonitorAsync("game-1", "B")).Status);
        using var mode = await source.Client.PostAsJsonAsync(GamePath + "mode", new SetGameModeRequestDto("programmed"));
        var channel = source.Results.Open();
        Task? shutdown = null;
        try
        {
            using var accepted = await source.Client.PostAsJsonAsync(GamePath + "program", Moves(2, channel.Id));
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var ids = (await accepted.Content.ReadFromJsonAsync<GameProgramResponseDto>())!.CommandIds!;
            Assert.Equal(ids[0], (await NextStep(channel)).CommandId);
            if (remote)
            {
                using var start = await source.Client.PostAsJsonAsync(GamePath + "start", new StartGameRequestDto("realtime", "manual"));
                Assert.Equal(HttpStatusCode.OK, start.StatusCode);
            }
            else shutdown = source.App.StopAsync();
            var last = await NextStep(channel);
            Assert.Equal(ids[1], last.CommandId);
            Assert.Equal("program_cancelled", last.Error!.Code);
        }
        finally { source.Results.Finish(channel); }
        if (shutdown is not null) await shutdown.WaitAsync(Timeout);
    }
}

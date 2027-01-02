using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public void SessionValidationRejectsContradictorySnapshots()
    {
        var ship = new GameObjectSnapshotDto("ship-1", [0, 0], [1, 2]);
        var outcome = new GameOutcomeDto("exited", null, null, "exit", DateTimeOffset.UtcNow);
        var finished = new GameSessionSnapshotDto(new("finished", "manual"), outcome, [ship]);
        bool Valid(GameSessionSnapshotDto session, bool pending = false)
        {
            var builder = new ServerSnapshotValidatorBuilder();
            builder.BeginServer(1, 0);
            builder.BeginGame("game-1", 0, "worker-1");
            builder.AddObject(ship);
            if (pending) builder.AddPendingCommand(Request());
            builder.ConfigureSession(session);
            builder.EndGame();
            builder.EndServer();
            return builder.IsValid;
        }

        Assert.True(Valid(finished));
        Assert.False(Valid(finished, pending: true));
        Assert.False(Valid(finished with { Outcome = null }));
        Assert.False(Valid(finished with { Mode = new("realtime", "manual") }));
        Assert.False(Valid(finished with { Mode = new("unknown", "manual") }));
        Assert.False(Valid(finished with { InitialObjects = null! }));
        Assert.False(Valid(finished with { InitialObjects = [ship with { Id = "missing" }] }));
        Assert.False(Valid(finished with { InitialObjects = [ship with { Health = -1 }] }));
        Assert.False(Valid(finished with { Outcome = outcome with { Status = "draw" } }));
        Assert.False(Valid(finished with { Outcome = outcome with { Status = "won", WinnerId = "unknown", LoserId = ship.Id } }));
    }

    [Fact]
    public async Task LegacySnapshotWithoutSessionUsesManualRealtimeMode()
    {
        var path = Path.Combine(Path.GetTempPath(), $"legacy-{Guid.NewGuid():N}.json");
        try
        {
            var builder = new ServerSnapshotDocumentBuilder();
            builder.BeginServer(1, 0);
            builder.BeginGame("game-1", 0, "worker-1");
            builder.AddObject(new("ship-1", [0, 0], [1, 2]));
            builder.EndGame();
            builder.EndServer();
            var json = builder.ToJson();
            Assert.DoesNotContain("\"session\"", json);
            await File.WriteAllTextAsync(path, json);
            var options = Options();
            options.RestoreSnapshotPath = path;
            await using var server = await RunningServer.Start(options);
            Assert.Equal(new GameModeViewDto("realtime", "manual", false), server.Modes.ReadMode("game-1"));
            using var move = await server.Client.PostAsJsonAsync("/commands", Request());
            Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("exited")]
    [InlineData("won")]
    [InlineData("lost")]
    public async Task FinishedSession_StaysClosedUntilNewStart(string status)
    {
        var path = Path.Combine(Path.GetTempPath(), $"session-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.SaveSnapshotPath = path;
            var ships = options.Games[0].Objects;
            ships[0].Health = status == "lost" ? 5 : 100;
            ships[0].FuelLevel = 10;
            ships[0].FuelConsumption = 1;
            ships.Add(new() { Id = "ship-2", Position = [1, 2], Velocity = [0, 0], Health = 5 });
            string outcome;
            await using (var first = await RunningServer.Start(options))
            {
                var start = new StartGameRequestDto("realtime", "manual",
                    new(CheckCollisions: status != "exited", CollisionDamage: status == "exited" ? null : 10));
                using var begin = await first.Client.PostAsJsonAsync(GamePath + "start", start);
                begin.EnsureSuccessStatusCode();
                using var move = await first.Client.PostAsJsonAsync("/commands", Request());
                Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
                await first.NextLog();
                if (status == "exited")
                {
                    using var exit = await first.Client.PostAsync(GamePath + "exit", null);
                    exit.EnsureSuccessStatusCode();
                }
                using var deadline = new CancellationTokenSource(Timeout);
                JsonElement result;
                do
                {
                    var state = await first.Client.GetFromJsonAsync<JsonElement>(GamePath + "state", deadline.Token);
                    result = state.GetProperty("outcome");
                } while (result.ValueKind == JsonValueKind.Null);
                Assert.Equal(status, result.GetProperty("status").GetString());
                outcome = result.GetRawText();
                await first.App.StopAsync().WaitAsync(Timeout);
            }

            var restart = Options();
            restart.RestoreSnapshotPath = path;
            await using var second = await RunningServer.Start(restart);
            var client = second.Client;
            using var rejected = await client.PostAsJsonAsync("/commands", Request());
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var program = await client.PostAsJsonAsync(GamePath + "program", Moves(1, "unused"));
            Assert.Equal(HttpStatusCode.BadRequest, program.StatusCode);
            using var change = await client.PostAsJsonAsync(GamePath + "mode", new SetGameModeRequestDto("programmed"));
            Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
            using var again = await client.PostAsync(GamePath + "exit", null);
            again.EnsureSuccessStatusCode();
            var saved = await client.GetFromJsonAsync<JsonElement>(GamePath + "state");
            Assert.Equal("finished", saved.GetProperty("mode").GetProperty("name").GetString());
            Assert.Equal(outcome, saved.GetProperty("outcome").GetRawText());
            Assert.Equal(9, saved.GetProperty("ships")[0].GetProperty("fuelLevel").GetInt32());

            using var fresh = await client.PostAsJsonAsync(GamePath + "start", new StartGameRequestDto("realtime", "manual"));
            fresh.EnsureSuccessStatusCode();
            var reset = await client.GetFromJsonAsync<JsonElement>(GamePath + "state");
            Assert.Equal(JsonValueKind.Null, reset.GetProperty("outcome").ValueKind);
            var player = reset.GetProperty("ships")[0];
            Assert.Equal(10, player.GetProperty("fuelLevel").GetInt32());
            Assert.Equal(0, player.GetProperty("position")[0].GetInt32());
            Assert.Equal(ships[0].Health, player.GetProperty("health").GetInt32());
            Assert.Equal(5, reset.GetProperty("ships")[1].GetProperty("health").GetInt32());
            using var allowed = await client.PostAsJsonAsync("/commands", Request());
            Assert.Equal(HttpStatusCode.Accepted, allowed.StatusCode);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task StoppedProgram_RestoresModeAndCompletedStepsOnly()
    {
        var path = Path.Combine(Path.GetTempPath(), $"program-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.SaveSnapshotPath = path;
            await using (var first = await RunningServer.Start(options))
            {
                first.Modes.DelayStep = token => Task.Delay(System.Threading.Timeout.Infinite, token);
                using var mode = await first.Client.PostAsJsonAsync(GamePath + "mode", new SetGameModeRequestDto("programmed", "bot"));
                mode.EnsureSuccessStatusCode();
                var channel = first.Results.Open();
                Task stopping;
                try
                {
                    using var run = await first.Client.PostAsJsonAsync(GamePath + "program", Moves(3, channel.Id));
                    Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
                    Assert.Equal("succeeded", (await NextStep(channel)).Status);
                    stopping = first.App.StopAsync();
                    Assert.Equal("program_cancelled", (await NextStep(channel)).Error!.Code);
                    Assert.Equal("program_cancelled", (await NextStep(channel)).Error!.Code);
                }
                finally { first.Results.Finish(channel); }
                await stopping.WaitAsync(Timeout);
            }

            var restart = Options();
            restart.RestoreSnapshotPath = path;
            await using var second = await RunningServer.Start(restart);
            Assert.Equal(new GameModeViewDto("programmed", "bot", false), second.Modes.ReadMode("game-1"));
            await second.App.StopAsync().WaitAsync(Timeout);
            Assert.Equal(new NVector(1, 2), second.ReadPosition("game-1"));
        }
        finally { File.Delete(path); }
    }
}

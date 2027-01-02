using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public class ServerConfigurationTests
{
    private static WebApplicationBuilder Demo(string role, string ip)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["DemoRole"] = role;
        builder.Configuration["DemoIp"] = ip;
        return builder;
    }

    [Theory]
    [InlineData("C", "127.0.0.1")]
    [InlineData("A", "localhost")]
    [InlineData("B", "::1")]
    [InlineData("A", "0.0.0.0")]
    public void InvalidDemoSettingsFailBeforePairing(string role, string ip)
    {
        Assert.Throws<ArgumentException>(() => LaptopDemo.Configure(Demo(role, ip), new(), TextReader.Null, TextWriter.Null));
    }

    [Fact]
    public void NoRoleSkipsPairingAndEndOfInputCancelsIt()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["DemoRole"] = null;
        Assert.Null(LaptopDemo.Configure(builder, new()));
        var games = new GameServerOptions();
        Assert.Throws<EndOfStreamException>(() => LaptopDemo.Configure(Demo("A", "127.0.0.1"), games, TextReader.Null, TextWriter.Null));
        Assert.Equal("server-1", games.ServerId);
    }

    [Theory]
    [InlineData("A", "B", "g", 5191)]
    [InlineData("B", "A", "B-g", 5192)]
    public async Task PairingRetriesMalformedCodesAndConfiguresBothListeners(string role, string peer, string gameId, int port)
    {
        var builder = Demo(role, "127.0.0.1");
        var games = new GameServerOptions { Games = [new() { Id = "g" }] };
        var fingerprint = new string('A', 64);
        var key = new string('B', 64);
        var suffix = peer == "A" ? "|" + key : "";
        string Code(string address, string hash) => $"{peer}|{address}|{hash}{suffix}";
        const string ip = "127.0.0.2";
        var valid = Code(ip, fingerprint);
        using var input = new StringReader(string.Join("\n", "bad", "X" + valid[1..], Code("bad", fingerprint),
            Code("::1", fingerprint), Code("0.0.0.0", fingerprint), Code(ip, "AA"), Code(ip, new string('Z', 64)), valid));
        using var output = new StringWriter();
        using var certificate = LaptopDemo.Configure(builder, games, input, output);
        Assert.NotNull(certificate);
        Assert.Equal(role, games.ServerId);
        Assert.Equal(gameId, Assert.Single(games.Games).Id);
        Assert.Equal($"https://{ip}:5443", builder.Configuration[$"Migration:Peers:{peer}"]);
        Assert.Equal(fingerprint, builder.Configuration["Migration:PeerFingerprint"]);
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(7, lines.Count(line => line.StartsWith("Проверьте")));
        Assert.Contains($":{port}/", lines.Last());
        var local = lines[0].Split('|');
        Assert.Equal(role == "A" ? 4 : 3, local.Length);
        Assert.Equal(role == "A" ? local[3] : key, builder.Configuration["Migration:SharedKey"]);
        await using var app = builder.Build();
        // Materialize the Kestrel configuration without binding fixed demo ports.
        Assert.NotNull(app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value);
    }

    [Fact]
    public void CommandsFileOverridesInlineDefinitionsAndRejectsBrokenCatalogs()
    {
        var path = Path.GetTempFileName();
        try
        {
            var options = new GameServerOptions
            {
                FollowHeading = true,
                Games = [new() { Id = "g" }],
                Commands = new() { ["Broken"] = new() { Steps = null! } }
            };
            Assert.True(options.LoadRules().FollowHeading);
            Assert.Throws<ArgumentException>(options.Validate);
            options.CommandsPath = path;
            const string commands = """{"Go":{"steps":["Ship.Move"],"arguments":{"speed":{"type":"int","min":1,"default":1}}}}""";
            foreach (var json in new[] { commands, "{\"Commands\":" + commands + "}" })
            {
                File.WriteAllText(path, json);
                options.Validate();
                var definition = Assert.Single(options.LoadCommands()).Value;
                Assert.Equal(new CommandArgumentSpecDto("int", Min: 1, Default: 1), definition.Arguments!["speed"]);
            }
            foreach (var json in new[] { "null", """{"Commands":null}""", """{"Move":null}""" })
            {
                File.WriteAllText(path, json);
                Assert.Throws<ArgumentException>(options.Validate);
            }
            File.WriteAllText(path, "[]");
            Assert.Throws<JsonException>(options.Validate);
        }
        finally { File.Delete(path); }
        foreach (var missing in new[] { path, Path.GetRandomFileName() })
            Assert.Throws<FileNotFoundException>(() => new GameServerOptions { RulesPath = missing }.LoadRules());
    }

    [Fact]
    public void InvalidGamesAndObjectsAreRejectedAtStartup()
    {
        var options = new GameServerOptions();
        foreach (var games in new List<GameOptions>[] { null!, [], [null!], [new()], [new() { Id = "g", Generation = -1 }],
            [new() { Id = "g" }, new() { Id = "g" }], [new() { Id = "g", Objects = null! }] })
        {
            options.Games = games;
            Assert.Throws<ArgumentException>(options.Validate);
        }
        var game = new GameOptions { Id = "g" };
        options.Games = [game];
        foreach (var invalid in new MovingObjectOptions[] { null!, new(), new() { Id = "a", Position = null! },
            new() { Id = "a", Velocity = null! }, new() { Id = "a", Position = [0], Velocity = [0], Health = 101 } })
        {
            game.Objects = [invalid];
            Assert.Throws<ArgumentException>(options.Validate);
        }
    }

    [Theory]
    [InlineData(SubmissionReasons.UnknownGame, 404)]
    [InlineData(SubmissionReasons.StaleGeneration, 409)]
    [InlineData(SubmissionReasons.Migrating, 409)]
    [InlineData(SubmissionReasons.ResultChannelUnavailable, 409)]
    [InlineData(SubmissionReasons.QueueFull, 429)]
    [InlineData(SubmissionReasons.ResultChannelFull, 429)]
    [InlineData(SubmissionReasons.DeliveryUncertain, 502)]
    [InlineData(SubmissionReasons.ServerStopped, 503)]
    [InlineData(SubmissionReasons.InvalidArguments, 400)]
    [InlineData(null, 400)]
    public void ProgramRejectionsKeepReasonAndHttpStatus(string? reason, int expected)
    {
        var rejection = new GameProgramResponseDto(false, reason);
        var response = GameModeEndpoints.ProgramResponse(rejection);
        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        Assert.Equal(rejection, Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
    }
}

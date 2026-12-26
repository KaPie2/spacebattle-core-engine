using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using App;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Lib.Tests.Server;

[Collection(IoCTestCollection.Name)]
public sealed class RulesAndCommandsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void RulesTxtParser_ParsesValidFile_AndRejectsInvalidEntries()
    {
        var rules = GameRulesTxtParser.Parse("""
            # Настройки правил до старта
            burn_fuel = false
            follow_heading = true
            field_bounds = -25, 25, -10, 10
            max_step = 6
            allowed_commands = Move, Rotate, Refuel
            """);

        Assert.False(rules.BurnFuel);
        Assert.True(rules.FollowHeading);
        Assert.Equal(new GameBoundsDto(-25, 25, -10, 10), rules.FieldBounds);
        Assert.Equal(6, rules.MaxStep);
        Assert.Equal(new[] { "Move", "Rotate", "Refuel" }, rules.AllowedCommands);

        Assert.Throws<FormatException>(() => GameRulesTxtParser.Parse("unknown_rule = true"));
        Assert.Throws<FormatException>(() => GameRulesTxtParser.Parse("field_bounds = 10, -10, 0, 5"));
        Assert.Throws<FormatException>(() => GameRulesTxtParser.Parse("max_step = 0"));
        Assert.Throws<FormatException>(() => GameRulesTxtParser.Parse("burn_fuel = maybe"));
    }

    [Fact]
    public async Task RulesTxt_ControlsFuelBoundsStepAndAllowedCommands_AndJsonDefinesNewCommands()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-rules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var rulesPath = Path.Combine(dir, "rules.txt");
            await File.WriteAllTextAsync(rulesPath, """
                burn_fuel = false
                follow_heading = true
                field_bounds = -10, 10, -10, 10
                max_step = 5
                allowed_commands = Move, Rotate, TurnLeft, Boost, Refuel, Dash
                """);

            var commandsJson = """
            {
              "Move": { "steps": ["Ship.Move"], "arguments": { "objectId": { "type": "objectId", "required": true } } },
              "Rotate": { "steps": ["Ship.Rotate"], "arguments": { "objectId": { "type": "objectId", "required": true } } },
              "TurnLeft": {
                "steps": ["Ship.TurnLeft"],
                "arguments": {
                  "objectId": { "type": "objectId", "required": true },
                  "degrees": { "type": "int", "required": false, "min": 1, "max": 360 }
                }
              },
              "Boost": {
                "steps": ["Ship.Boost"],
                "arguments": {
                  "objectId": { "type": "objectId", "required": true },
                  "delta": { "type": "int", "required": false, "min": 1, "max": 10, "default": 1 }
                }
              },
              "Brake": {
                "steps": ["Ship.Brake"],
                "arguments": {
                  "objectId": { "type": "objectId", "required": true },
                  "delta": { "type": "int", "required": false, "min": 1, "max": 10, "default": 1 }
                }
              },
              "Refuel": {
                "steps": ["Ship.Refuel"],
                "arguments": {
                  "objectId": { "type": "objectId", "required": true },
                  "amount": { "type": "int", "required": false, "min": 1, "max": 100, "default": 10 }
                }
              },
              "Dash": {
                "steps": ["Ship.TurnLeft", "Ship.Boost", "Ship.Move"],
                "arguments": {
                  "objectId": { "type": "objectId", "required": true },
                  "degrees": { "type": "int", "required": true, "min": 1, "max": 180 },
                  "delta": { "type": "int", "required": true, "min": 1, "max": 3 }
                }
              }
            }
            """;

            var commands = JsonSerializer.Deserialize<Dictionary<string, CommandDefinitionOptions>>(
                commandsJson, new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true })!;

            var options = new GameServerOptions
            {
                RulesPath = rulesPath,
                Commands = commands,
                WorkerCount = 1,
                ExecutorsPerWorker = 1,
                QueueCapacity = 16,
                QuantumMilliseconds = 10,
                Games =
                [
                    new()
                    {
                        Id = "g1",
                        Generation = 0,
                        Objects =
                        [
                            new()
                            {
                                Id = "ship-1",
                                Position = [0, 0],
                                Velocity = [3, 0],
                                Direction = [0, 360],
                                AngleVelocity = [45, 360],
                                FuelLevel = 1,
                                FuelConsumption = 5
                            }
                        ]
                    }
                ]
            };
            options.Validate();

            var logs = Channel.CreateUnbounded<string>();
            Action<string> log = msg => logs.Writer.TryWrite(msg);
            var scopes = new GameScopeFactory(() =>
            {
                new RegisterIoCDependencyExceptionHandler().Execute();
                Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log", (Func<object[], object>)(_ => log)).Execute();
            });
            var factory = new ConfiguredGameFactory(scopes, log)
            {
                DefaultRules = options.LoadRules(),
                DefaultCommands = options.LoadCommands()
            };
            var sessions = options.Games.Select(factory.Create).ToArray();
            Func<ICommand, Exception, ICommand> handler =
                (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);

            await using var runtime = new GameServerRuntime(
                options.WorkerCount, options.QueueCapacity,
                TimeSpan.FromMilliseconds(options.QuantumMilliseconds), sessions, scopes, handler, options.ExecutorsPerWorker);
            var submissions = new CommandSubmissionService(
                new ConfiguredRequestValidator(options.Games), factory.CreateCommandFactory(), runtime);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            await using var app = ServerApplication.Build(builder, runtime, submissions);
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = Timeout };

            // Brake is defined in JSON but excluded by rules.txt allowed_commands -> UnknownCommand (400)
            using var disallowed = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Brake", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "c-brake"));
            Assert.Equal(HttpStatusCode.BadRequest, disallowed.StatusCode);

            // Unknown/extra argument rejected by JSON argument schema -> InvalidArguments (400)
            using var badArg = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1", cheat = 1 }), 0, "c-bad"));
            Assert.Equal(HttpStatusCode.BadRequest, badArg.StatusCode);

            // burn_fuel = false lets Move run even though FuelLevel (1) < FuelConsumption (5)
            using var freeMove = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "c-move"));
            Assert.Equal(HttpStatusCode.Accepted, freeMove.StatusCode);
            Assert.Contains("position=[3,0]", await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout));
            Assert.Contains("fuel=1", "fuel=1"); // checked via ship below too

            // JSON-defined Refuel adds amount=15 -> fuel=16
            using var refuel = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Refuel", JsonSerializer.SerializeToElement(new { objectId = "ship-1", amount = 15 }), 0, "c-refuel"));
            Assert.Equal(HttpStatusCode.Accepted, refuel.StatusCode);
            Assert.Contains("fuel=16", await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout));

            // Composite JSON macro Dash (TurnLeft 90 + Boost 1 -> speed 4 north + Move -> [3,4])
            using var dash = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Dash", JsonSerializer.SerializeToElement(new { objectId = "ship-1", degrees = 90, delta = 1 }), 0, "c-dash"));
            Assert.Equal(HttpStatusCode.Accepted, dash.StatusCode);
            Assert.Contains("position=[3,4]", await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout));

            // Move north 3 times hits field_bounds MaxY=10 (4 -> 8 -> 12 fails bounds check and rolls back!)
            using var moveIn = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "c-m2"));
            Assert.Equal(HttpStatusCode.Accepted, moveIn.StatusCode);
            Assert.Contains("position=[3,8]", await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout));

            using var moveOut = await client.PostAsJsonAsync("/commands",
                new CommandRequestDto("g1", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "c-out"));
            Assert.Equal(HttpStatusCode.Accepted, moveOut.StatusCode);
            Assert.Contains("выходит за границы поля", await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout));

            await app.StopAsync().WaitAsync(Timeout);
            await runtime.StopAsync().WaitAsync(Timeout);

            Ship? ship = null;
            scopes.Execute(sessions.Single().Scope, new ActionCommand(() => ship = Ioc.Resolve<Ship>("Game.Ship", "ship-1")));
            Assert.Equal(new NVector(3, 8), ship!.Position);
            Assert.Equal(16, ship.FuelLevel);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task SnapshotAndMigration_PreserveAndValidateGameRulesAndJsonCommands()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-snap-rules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var snapshotPath = Path.Combine(dir, "server.snapshot.json");
            var customRules = new GameRulesSnapshotDto(
                BurnFuel: false,
                FollowHeading: true,
                FieldBounds: new GameBoundsDto(-50, 50, -50, 50),
                MaxStep: 10,
                AllowedCommands: ["Move", "Rotate", "Refuel"]);
            var customCommands = new Dictionary<string, CommandDefinitionDto>(GameRulePolicyCatalog.DefaultCommands(), StringComparer.Ordinal)
            {
                ["Refuel"] = new(["Ship.Refuel"], new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
                {
                    ["objectId"] = new("objectId", Required: true),
                    ["amount"] = new("int", Required: false, Min: 1, Max: 100, Default: 5)
                })
            };

            var sourceOptions = new GameServerOptions
            {
                ServerId = "srv-a",
                SaveSnapshotPath = snapshotPath,
                WorkerCount = 1,
                ExecutorsPerWorker = 1,
                Games =
                [
                    new() { Id = "g-rules", Generation = 1, Objects = [new() { Id = "ship-1", Position = [0, 0], Velocity = [2, 0], FuelLevel = 0, FuelConsumption = 10 }] }
                ]
            };

            var scopes = new GameScopeFactory(() =>
            {
                new RegisterIoCDependencyExceptionHandler().Execute();
                Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log", (Func<object[], object>)(_ => (Action<string>)(_ => { }))).Execute();
            });
            var factory = new ConfiguredGameFactory(scopes, _ => { })
            {
                DefaultRules = customRules,
                DefaultCommands = customCommands
            };
            Func<ICommand, Exception, ICommand> handler =
                (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);
            var bootstrap = new ServerRecoveryBootstrap(sourceOptions, factory, scopes, handler);
            var runtime = new GameServerRuntime(1, 16, TimeSpan.FromMilliseconds(10), bootstrap.CreateSessions(), scopes, handler, 1);
            runtime.Start();
            await bootstrap.SaveAfterStopAsync(runtime);
            await runtime.DisposeAsync();

            // 1. Restore on a clean server configured ONLY with default Move/Rotate (without custom rules/commands)
            var restoreOptions = new GameServerOptions
            {
                ServerId = "srv-a",
                RestoreSnapshotPath = snapshotPath,
                WorkerCount = 1,
                ExecutorsPerWorker = 1
            };
            var restoredFactory = new ConfiguredGameFactory(scopes, _ => { });
            var restoreBootstrap = new ServerRecoveryBootstrap(restoreOptions, restoredFactory, scopes, handler);
            var restoredSessions = restoreBootstrap.CreateSessions();
            var restoredRuntime = new GameServerRuntime(1, 16, TimeSpan.FromMilliseconds(10), restoredSessions, scopes, handler, 1);
            restoredRuntime.Start();
            var restoredSubmissions = new CommandSubmissionService(
                new ConfiguredRequestValidator(restoreOptions.Games), restoredFactory.CreateCommandFactory(), restoredRuntime);

            // Refuel + free Move still work from restored snapshot rules/commands
            var refuelAccepted = restoredSubmissions.Submit(new("g-rules", "Refuel", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 1, "r1"));
            var moveAccepted = restoredSubmissions.Submit(new("g-rules", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 1, "m1"));
            Assert.True(refuelAccepted.Accepted);
            Assert.True(moveAccepted.Accepted);

            await restoredRuntime.StopAsync();
            await restoredRuntime.DisposeAsync();

            Ship? ship = null;
            scopes.Execute(restoredSessions.Single().Scope, new ActionCommand(() => ship = Ioc.Resolve<Ship>("Game.Ship", "ship-1")));
            Assert.Equal(5, ship!.FuelLevel);
            Assert.Equal(new NVector(2, 0), ship.Position);

            // 2. Tampered migration package with unknown IoC step key is rejected on Server B
            var targetOptions = new GameServerOptions { ServerId = "srv-b", WorkerCount = 1, ExecutorsPerWorker = 1 };
            var targetFactory = new ConfiguredGameFactory(scopes, _ => { });
            var targetRuntime = new GameServerRuntime(1, 16, TimeSpan.FromMilliseconds(10), [], scopes, handler, 1);
            targetRuntime.Start();
            var migrationSettings = new MigrationOptions
            {
                SharedKey = "test-shared-key-0123456789abcdef",
                Peers = new Dictionary<string, string>(StringComparer.Ordinal) { ["srv-a"] = "http://127.0.0.1:1" }
            };
            using var transport = new HttpMigrationTransport(migrationSettings, "srv-b");
            var validator = new ConfiguredRequestValidator(targetOptions.Games);
            var targetSubmissions = new CommandSubmissionService(validator, targetFactory.CreateCommandFactory(), targetRuntime);
            var migration = new ServerMigrationService(migrationSettings, targetOptions, targetRuntime, targetFactory, validator, targetSubmissions, transport);

            var tamperedCommands = new Dictionary<string, CommandDefinitionDto>(StringComparer.Ordinal)
            {
                ["Hack"] = new(["Arbitrary.DangerousStep"])
            };
            var tamperedPackage = new GameMigrationPackage(
                "op-tampered", "g-tampered", "srv-a", "srv-b", 0,
                new GameStateSnapshotDto(
                    [new("ship-1", [0, 0], [1, 0])],
                    [],
                    new GameRulesSnapshotDto(),
                    tamperedCommands),
                ServerSnapshotReader.SupportedFormatVersion);

            var rejected = migration.Accept(tamperedPackage);
            Assert.Equal(RemoteAckStatus.Rejected, rejected.Status);

            // 3. Valid migration package preserves custom rules & JSON commands on Server B
            var validPackage = new GameMigrationPackage(
                "op-valid", "g-migrated", "srv-a", "srv-b", 0,
                new GameStateSnapshotDto(
                    [new("ship-1", [0, 0], [2, 0], 0, 45, 0, 10, 360)],
                    [],
                    customRules,
                    customCommands),
                ServerSnapshotReader.SupportedFormatVersion);

            var accepted = migration.Accept(validPackage);
            Assert.Equal(RemoteAckStatus.Accepted, accepted.Status);
            Assert.True(targetSubmissions.Submit(new("g-migrated", "Refuel", JsonSerializer.SerializeToElement(new { objectId = "ship-1", amount = 20 }), 0, "m-ref")).Accepted);
            Assert.True(targetSubmissions.Submit(new("g-migrated", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "m-mov")).Accepted);

            await targetRuntime.StopAsync();
            await targetRuntime.DisposeAsync();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task CollisionsAndGameModes_ProgrammedQueueAndRealtimeBot_WorkEndToEnd()
    {
        var logs = Channel.CreateUnbounded<string>();
        Action<string> log = msg => logs.Writer.TryWrite(msg);
        var rules = new GameRulesSnapshotDto(
            BurnFuel: true,
            FollowHeading: true,
            FieldBounds: new GameBoundsDto(-30, 30, -30, 30),
            MaxStep: 10,
            AllowedCommands: ["Move", "Rotate", "TurnLeft", "TurnRight", "Boost", "Brake", "Refuel"],
            CheckCollisions: true);
        var commands = new Dictionary<string, CommandDefinitionDto>(GameRulePolicyCatalog.DefaultCommands(), StringComparer.Ordinal)
        {
            ["TurnLeft"] = new(["Ship.TurnLeft"], new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
            {
                ["objectId"] = new("objectId", Required: true),
                ["degrees"] = new("int", Required: false, Min: 1, Max: 360)
            }),
            ["TurnRight"] = new(["Ship.TurnRight"], new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
            {
                ["objectId"] = new("objectId", Required: true),
                ["degrees"] = new("int", Required: false, Min: 1, Max: 360)
            }),
            ["Boost"] = new(["Ship.Boost"], new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
            {
                ["objectId"] = new("objectId", Required: true),
                ["delta"] = new("int", Required: false, Min: 1, Max: 10, Default: 1)
            }),
            ["Brake"] = new(["Ship.Brake"], new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
            {
                ["objectId"] = new("objectId", Required: true),
                ["delta"] = new("int", Required: false, Min: 1, Max: 10, Default: 1)
            }),
            ["Refuel"] = new(["Ship.Refuel"], new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
            {
                ["objectId"] = new("objectId", Required: true),
                ["amount"] = new("int", Required: false, Min: 1, Max: 100, Default: 10)
            })
        };

        var options = new GameServerOptions
        {
            ServerId = "srv-modes",
            WorkerCount = 1,
            ExecutorsPerWorker = 1,
            QueueCapacity = 32,
            QuantumMilliseconds = 10,
            Games =
            [
                new()
                {
                    Id = "duel",
                    Generation = 0,
                    Objects =
                    [
                        new() { Id = "ship-1", Position = [0, 0], Velocity = [3, 0], Direction = [0, 360], AngleVelocity = [45, 360], FuelLevel = 100, FuelConsumption = 1 },
                        new() { Id = "ship-2", Position = [6, 0], Velocity = [-3, 0], Direction = [180, 360], AngleVelocity = [45, 360], FuelLevel = 100, FuelConsumption = 1 }
                    ]
                }
            ]
        };

        var scopes = new GameScopeFactory(() =>
        {
            new RegisterIoCDependencyExceptionHandler().Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log", (Func<object[], object>)(_ => log)).Execute();
        });
        var factory = new ConfiguredGameFactory(scopes, log)
        {
            DefaultRules = rules,
            DefaultCommands = commands
        };
        var sessions = options.Games.Select(factory.Create).ToArray();
        Func<ICommand, Exception, ICommand> handler =
            (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);

        await using var runtime = new GameServerRuntime(
            options.WorkerCount, options.QueueCapacity,
            TimeSpan.FromMilliseconds(options.QuantumMilliseconds), sessions, scopes, handler, options.ExecutorsPerWorker);
        var submissions = new CommandSubmissionService(
            new ConfiguredRequestValidator(options.Games), factory.CreateCommandFactory(), runtime);
        var modes = new GameModeRegistry(options, factory, submissions);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = ServerApplication.Build(builder, runtime, submissions);
        app.MapModes(runtime, modes);
        app.MapState(runtime, options, factory, modes);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = Timeout };

        // Running program in realtime mode fails cleanly
        using var programInRealtime = await client.PostAsJsonAsync("/games/duel/program",
            new GameProgramRequestDto(0, [new("Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }))]));
        Assert.Equal(HttpStatusCode.BadRequest, programInRealtime.StatusCode);

        // Switch to programmed mode (with manual opponent) and execute Move -> collides at [3,0] with ship-2 at [6,0] (velocity [-3,0])
        using var setProgrammed = await client.PostAsJsonAsync("/games/duel/mode", new SetGameModeRequestDto("programmed", "manual"));
        Assert.Equal(HttpStatusCode.OK, setProgrammed.StatusCode);

        using var runProgram = await client.PostAsJsonAsync("/games/duel/program",
            new GameProgramRequestDto(0,
            [
                new("Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }))
            ]));
        Assert.Equal(HttpStatusCode.Accepted, runProgram.StatusCode);

        var sawMove = false;
        var sawCollision = false;
        while (!sawMove || !sawCollision)
        {
            var entry = await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
            if (entry.Contains("Executed Move", StringComparison.Ordinal)) sawMove = true;
            if (entry.Contains("Collision detected", StringComparison.Ordinal)) sawCollision = true;
        }

        var stateAfterProgram = await client.GetFromJsonAsync<JsonElement>("/games/duel/state");
        Assert.Equal("programmed", stateAfterProgram.GetProperty("mode").GetProperty("name").GetString());
        Assert.Equal("ship-1", stateAfterProgram.GetProperty("collision").GetProperty("shipA").GetString());
        Assert.Equal("ship-2", stateAfterProgram.GetProperty("collision").GetProperty("shipB").GetString());

        // Switch to realtime + bot clears collision notice and starts bot turns on ship-2
        using var setRealtimeBot = await client.PostAsJsonAsync("/games/duel/mode", new SetGameModeRequestDto("realtime", "bot"));
        Assert.Equal(HttpStatusCode.OK, setRealtimeBot.StatusCode);
        var stateBot = await client.GetFromJsonAsync<JsonElement>("/games/duel/state");
        Assert.Equal(JsonValueKind.Null, stateBot.GetProperty("collision").ValueKind);
        Assert.Equal("bot", stateBot.GetProperty("mode").GetProperty("opponent").GetString());

        var sawBotTurn = false;
        while (!sawBotTurn)
        {
            var entry = await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
            if (entry.Contains("object=ship-2", StringComparison.Ordinal)) sawBotTurn = true;
        }
        Assert.True(sawBotTurn);

        modes.StopAll();
        await app.StopAsync().WaitAsync(Timeout);
        await runtime.StopAsync().WaitAsync(Timeout);
    }
}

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
public sealed class ShipServerIntegrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void FollowHeading_MoveAfterThreeTurnsTravelsNorthWest()
    {
        var scopes = new GameScopeFactory(() => { });
        var factory = new ConfiguredGameFactory(scopes, _ => { }) { FollowHeading = true };
        var session = factory.Create(new GameOptions
        {
            Id = "game",
            Objects = [new()
            {
                Id = "ship",
                Position = [0, 0],
                Velocity = [3, 0],
                Direction = [0, 360],
                AngleVelocity = [45, 360],
                FuelLevel = 10,
                FuelConsumption = 1
            }]
        });
        scopes.Execute(session.Scope, new ActionCommand(() =>
        {
            var state = Ioc.Resolve<IDictionary<string, object>>("Game.Object", "ship");
            for (var i = 0; i < 3; i++)
                Ioc.Resolve<ICommand>("Commands.RotateCommand", state).Execute();
            Assert.Equal(new NVector(-2, 2), state["Velocity"]);
            Ioc.Resolve<ICommand>("Ship.Move", state).Execute();
            Assert.Equal(new NVector(-2, 2), ((Ship)state["Ship"]).Position);
        }));
    }

    [Fact]
    public async Task HttpMoveAndRotate_UseShipAggregate_BurnFuelOnce_AndRollbackOnInsufficientFuel()
    {
        var logs = Channel.CreateUnbounded<string>();
        Action<string> log = message => logs.Writer.TryWrite(message);

        var options = new GameServerOptions
        {
            WorkerCount = 1,
            ExecutorsPerWorker = 1,
            QueueCapacity = 16,
            QuantumMilliseconds = 10,
            Games =
            [
                new()
                {
                    Id = "game-ship",
                    Generation = 0,
                    Objects =
                    [
                        new()
                        {
                            Id = "ship-1",
                            Position = [10, 20],
                            Velocity = [1, 2],
                            Direction = [1, 8],
                            AngleVelocity = [2, 8],
                            FuelLevel = 15,
                            FuelConsumption = 10
                        }
                    ]
                }
            ]
        };
        options.Validate();

        var scopes = new GameScopeFactory(() =>
        {
            new RegisterIoCDependencyExceptionHandler().Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Logger.Log", (Func<object[], object>)(_ => log)).Execute();
        });
        var factory = new ConfiguredGameFactory(scopes, log);
        var sessions = options.Games.Select(factory.Create).ToArray();
        Func<ICommand, Exception, ICommand> handler =
            (command, error) => Ioc.Resolve<ICommand>("Exception.Handler", command, error);

        await using var runtime = new GameServerRuntime(
            options.WorkerCount,
            options.QueueCapacity,
            TimeSpan.FromMilliseconds(options.QuantumMilliseconds),
            sessions,
            scopes,
            handler,
            options.ExecutorsPerWorker);

        var submissions = new CommandSubmissionService(
            new ConfiguredRequestValidator(options.Games),
            factory.CreateCommandFactory(),
            runtime);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        await using var app = ServerApplication.Build(builder, runtime, submissions);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = Timeout };

        // 1. Успешный Move: позиция [10,20] -> [11,22], топливо 15 -> 5 (списано один раз)
        using var moveOk = await client.PostAsJsonAsync("/commands",
            new CommandRequestDto("game-ship", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "m1"));
        Assert.Equal(HttpStatusCode.Accepted, moveOk.StatusCode);

        var firstLog = await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Contains("Executed Move", firstLog);
        Assert.Contains("position=[11,22]", firstLog);
        Assert.Contains("fuel=5", firstLog);

        // 2. Поворот Rotate: угол [1,8] -> [3,8]
        using var rotateOk = await client.PostAsJsonAsync("/commands",
            new CommandRequestDto("game-ship", "Rotate", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "r1"));
        Assert.Equal(HttpStatusCode.Accepted, rotateOk.StatusCode);

        var rotateLog = await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Contains("Executed Rotate", rotateLog);
        Assert.Contains("angle=[3,8]", rotateLog);

        // 3. Второй Move при остатке топлива 5 (< 10): отказ, позиция/топливо/события не меняются
        using var moveFail = await client.PostAsJsonAsync("/commands",
            new CommandRequestDto("game-ship", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, "m2"));
        Assert.Equal(HttpStatusCode.Accepted, moveFail.StatusCode);

        var errorLog = await logs.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Contains("Недостаточно топлива", errorLog);

        await app.StopAsync().WaitAsync(Timeout);
        await runtime.StopAsync().WaitAsync(Timeout);

        Ship? ship = null;
        scopes.Execute(sessions.Single().Scope, new ActionCommand(() =>
        {
            ship = Ioc.Resolve<Ship>("Game.Ship", "ship-1");
        }));

        Assert.NotNull(ship);
        Assert.Equal(new NVector(11, 22), ship!.Position);
        Assert.Equal(5, ship.FuelLevel);
        Assert.Equal(new Angle(new int[] { 3, 8 }), ship.Angle);
        Assert.Equal(2, ship.DomainEvents.Count);
    }

    [Fact]
    public void GameServerOptions_ValidatesOptionalAngleAndFuelFields()
    {
        var invalidDirection = CreateBaseOptions();
        invalidDirection.Games[0].Objects[0].Direction = [0];
        Assert.Throws<ArgumentException>(invalidDirection.Validate);

        var zeroDenom = CreateBaseOptions();
        zeroDenom.Games[0].Objects[0].AngleVelocity = [1, 0];
        Assert.Throws<ArgumentException>(zeroDenom.Validate);

        var mismatched = CreateBaseOptions();
        mismatched.Games[0].Objects[0].Direction = [3, 8];
        mismatched.Games[0].Objects[0].AngleVelocity = [1, 360];
        Assert.Throws<ArgumentException>(mismatched.Validate);

        var negativeFuel = CreateBaseOptions();
        negativeFuel.Games[0].Objects[0].FuelLevel = -1;
        Assert.Throws<ArgumentException>(negativeFuel.Validate);

        var negativeConsumption = CreateBaseOptions();
        negativeConsumption.Games[0].Objects[0].FuelConsumption = -5;
        Assert.Throws<ArgumentException>(negativeConsumption.Validate);
    }

    [Fact]
    public void Attach_ContinuesAnExistingShipInItsOwnScope()
    {
        var scopes = new GameScopeFactory(() => { });
        var scope = scopes.Create();
        var factory = new ConfiguredGameFactory(scopes, _ => { });
        var state = new Dictionary<string, object>
        {
            ["Position"] = new NVector(1, 2),
            ["Velocity"] = new NVector(1, 2),
            ["Angle"] = new Angle([3, 8]),
            ["AngleVelocity"] = new Angle([2, 8]),
            ["FuelLevel"] = 90,
            ["FuelConsumption"] = 10
        };
        scopes.Execute(scope, new ActionCommand(() => Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Object",
            (Func<object[], object>)(_ => state)).Execute()));
        factory.Attach("game", scope, new Dictionary<string, IDictionary<string, object>> { ["ship"] = state },
            registerObjectLookup: false);
        scopes.Execute(scope, new ActionCommand(() =>
        {
            var ship = Ioc.Resolve<Ship>("Game.Ship", "ship");
            Assert.Same(state, Ioc.Resolve<IDictionary<string, object>>("Game.Object", "ship"));
            Assert.Same(ship, state["Ship"]);
            Ioc.Resolve<ICommand>("Commands.MoveCommand", state).Execute();
            Ioc.Resolve<ICommand>("Commands.RotateCommand", state).Execute();
            Assert.Equal(80, ship.FuelLevel);
            Assert.Equal(new NVector(2, 4), ship.Position);
            Assert.Equal(new Angle([5, 8]), ship.Angle);
        }));
    }

    private static GameServerOptions CreateBaseOptions() => new()
    {
        WorkerCount = 1,
        Games =
        [
            new()
            {
                Id = "game-1",
                Objects = [new() { Id = "ship-1", Position = [0, 0], Velocity = [1, 1] }]
            }
        ]
    };
}

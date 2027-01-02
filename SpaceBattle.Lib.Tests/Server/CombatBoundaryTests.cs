using System.Text.Json;
using App;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Lib.Tests.Server;

[Collection(IoCTestCollection.Name)]
public class CombatBoundaryTests : IDisposable
{
    private readonly GameScopeFactory _scopes = new(() => { });
    private readonly ConfiguredGameFactory _factory;

    public CombatBoundaryTests()
    {
        new App.Scopes.InitCommand().Execute();
        _factory = new ConfiguredGameFactory(_scopes, _ => { });
    }

    public void Dispose() => Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();

    private sealed class ActionCommand(Action action) : ICommand
    {
        public void Execute() => action();
    }

    private static MovingObjectOptions Fighter(string name, int x, int health = 100) =>
        new() { Id = name, Position = [x, 0], Velocity = [0, 0], Health = health };

    private static Ship ShipAt(int x) => new("ship", new(x, 0), new(0, 0), new([90, 360]), 0, 0);

    [Theory]
    [InlineData(10, 5, 0, 0, 0, true)]     // Cross a stationary ship.
    [InlineData(10, 10, 0, 0, 0, true)]    // End of this step.
    [InlineData(10, 11, 0, 0, 0, true)]    // The bow reaches the other ship.
    [InlineData(10, 12, 0, 0, 0, false)]
    [InlineData(10, 15, 0, 0, 0, false)]   // Only the next step reaches it.
    [InlineData(10, 5, 2, 0, 0, false)]
    [InlineData(10, 5, -5, 0, 10, true)]   // Meet at t = 0.5.
    [InlineData(10, 5, -10, 0, 10, false)] // Same point at different times.
    [InlineData(100, 15, 0, 0, 0, true)]   // Outside the new position's neighboring cells.
    [InlineData(-100, -15, 0, 0, 0, true)]
    public void CollisionUsesExecutedStep(int speed, int x, int y, int vx, int vy, bool hit)
    {
        var first = Fighter("ship-1", 0);
        first.Velocity = [speed, 0];
        var second = Fighter("ship-2", x);
        second.Position = [x, y];
        second.Velocity = [vx, vy];
        var game = new GameOptions { Id = "g", Objects = [first, second] };
        var session = _factory.Create(game, new(CheckCollisions: true, CollisionDamage: 5), null);
        var move = _factory.CreateCommandFactory().Create(new("g", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0));
        _scopes.Execute(session.Scope, move);
        _factory.Publish("g");
        var ships = _factory.ReadShips("g");
        Assert.Equal(speed, ships[0].GetProperty("position")[0].GetInt32());
        Assert.Equal(hit, _factory.ReadCollision("g") is not null);
        Assert.All(ships.EnumerateArray(), ship => Assert.Equal(hit ? 95 : 100, ship.GetProperty("health").GetInt32()));
    }

    [Theory]
    [InlineData(0, 180, true)]
    [InlineData(90, 180, false)]
    [InlineData(0, 0, false)]
    public void CollisionUsesBothHeadingsAcrossGridBoundary(int heading, int otherHeading, bool hit)
    {
        var first = Fighter("ship-1", 8);
        first.Direction = [heading, 360];
        first.Velocity = [1, 0];
        var second = Fighter("ship-2", 11);
        second.Direction = [otherHeading, 360];
        var game = new GameOptions { Id = "g", Objects = [first, second] };
        var session = _factory.Create(game, new(CheckCollisions: true), null);
        var move = _factory.CreateCommandFactory().Create(new("g", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0));
        _scopes.Execute(session.Scope, move);
        Assert.Equal(hit, _factory.ReadCollision("g") is not null);
    }

    [Theory]
    [InlineData(5, "Ship.Rotate", 95)]
    [InlineData(15, "Ship.Rotate", 100)]
    [InlineData(5, "Ship.Move", 95)]
    [InlineData(15, "Ship.Move", 95)]
    [InlineData(10, "Ship.CheckCollisions", 95)]
    [InlineData(15, "Ship.CheckCollisions", 100)]
    public void CollisionChecksEachMoveOnceInConfiguredMacro(int x, string nextStep, int health)
    {
        var first = Fighter("ship-1", 0);
        first.Velocity = [10, 0];
        var game = new GameOptions { Id = "g", Objects = [first, Fighter("ship-2", x)] };
        var commands = new Dictionary<string, CommandDefinitionDto>
        {
            ["Go"] = new(["Ship.Move", nextStep], GameRulePolicyCatalog.DefaultCommands()["Move"].Arguments)
        };
        var session = _factory.Create(game, new(CheckCollisions: true, CollisionDamage: 5), commands);
        var go = _factory.CreateCommandFactory().Create(new("g", "Go", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0));
        _scopes.Execute(session.Scope, go);
        _factory.Publish("g");
        Assert.All(_factory.ReadShips("g").EnumerateArray(), ship => Assert.Equal(health, ship.GetProperty("health").GetInt32()));
    }

    [Fact]
    public void SpeedFuelAndFireUseDefaultsAndFailWithoutChangingShip()
    {
        var scope = _scopes.Create();
        _scopes.Execute(scope, new ActionCommand(() =>
        {
            new RegisterIoCDependencyShip().Execute();
            var ship = ShipAt(0);
            Ioc.Resolve<ICommand>("Ship.Boost", ship).Execute();
            Assert.Equal(new NVector(0, 1), ship.Velocity);
            Ioc.Resolve<ICommand>("Ship.Brake", ship, new Dictionary<string, object> { ["delta"] = 2 }).Execute();
            Assert.Equal(new NVector(0, 0), ship.Velocity);
            Ioc.Resolve<ICommand>("Ship.Refuel", ship).Execute();
            Assert.Equal(10, ship.FuelLevel);
            foreach (var (key, argument) in new[] { ("Ship.Refuel", "amount"), ("Ship.Fire", "damage"), ("Ship.Fire", "range") })
            {
                var command = Ioc.Resolve<ICommand>(key, ship, new Dictionary<string, object> { [argument] = 0 });
                Assert.Throws<ArgumentOutOfRangeException>(command.Execute);
            }
            Assert.Equal(10, ship.FuelLevel);
            ship.FuelLevel = int.MaxValue;
            Assert.Throws<OverflowException>(Ioc.Resolve<ICommand>("Ship.Refuel", ship).Execute);
            Assert.Equal(int.MaxValue, ship.FuelLevel);
            Ioc.Resolve<ICommand>("Ship.Fire", ship).Execute();
            Assert.Equal(100, ship.Health);
            ship.MaxHealth = 50;
            Assert.Equal(50, ship.Health);
            ship.MaxHealth = 150;
            Assert.Equal(50, ship.Health);
        }));
    }

    [Fact]
    public void InvalidDimensionsAreRejectedWithoutRotatingOrAccelerating()
    {
        var scope = _scopes.Create();
        _scopes.Execute(scope, new ActionCommand(() =>
        {
            new RegisterIoCDependencyShip { VelocityForHeading = (_, _) => new NVector(1) }.Execute();
            var ship = ShipAt(0);
            ship.AngleVelocity = new Angle([30, 360]);
            var state = new Dictionary<string, object> { ["Ship"] = ship };
            Assert.Throws<ArgumentException>(Ioc.Resolve<ICommand>("Ship.TurnLeft", state).Execute);
            Assert.Equal(90, ship.Angle.Degrees);
            Assert.Equal(new NVector(0, 0), ship.Velocity);
            var line = new Ship("line", new(0), new(1), new([0, 360]), 0, 0);
            Assert.Throws<ArgumentException>(Ioc.Resolve<ICommand>("Ship.Boost", line).Execute);
            Assert.Throws<ArgumentException>(Ioc.Resolve<ICommand>("Ship.AlignVelocity", line).Execute);
            Assert.Throws<ArgumentException>(Ioc.Resolve<ICommand>("Ship.Fire", line).Execute);
            Assert.Equal(new NVector(1), line.Velocity);
            var bounds = new FieldBoundsMotionPolicy(-5, 5, -5, 5);
            Assert.Throws<CommandException>(() => bounds.ValidateMove(line.Position, line.Velocity, new(1)));
            var step = new MaxStepMotionPolicy(2);
            step.ValidateMove(new(0, 0), new(-2, 2), new(-2, 2));
            Assert.Throws<CommandException>(() => step.ValidateMove(new(0, 0), new(0, -3), new(0, -3)));
        }));
    }

    [Theory]
    [InlineData(true, "lost")]
    [InlineData(false, "won")]
    public void FatalCollisionPublishesOutcomeAndRejectsQueuedMove(bool playerDies, string status)
    {
        var game = new GameOptions { Id = "g", Objects = [Fighter("ship-1", 0, playerDies ? 5 : 100), Fighter("ship-2", 1, playerDies ? 100 : 5)] };
        var session = _factory.Create(game, new(CheckCollisions: true, CollisionDamage: 10), null);
        var move = _factory.CreateCommandFactory().Create(new("g", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0));
        GameOutcomeDto? outcome = null;
        _factory.OnGameFinished = (_, result) => outcome = result;
        _scopes.Execute(session.Scope, new ActionCommand(() =>
        {
            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", playerDies ? "ship-2" : "ship-1");
            Ioc.Resolve<ICommand>("Ship.CheckCollisions", playerDies ? obj : obj["Ship"]).Execute();
        }));
        Assert.NotNull(_factory.ReadCollision("g"));
        Assert.Equal(status, outcome!.Status);
        Assert.Equal(playerDies ? "ship-1" : "ship-2", outcome.LoserId);
        Assert.Equal(outcome, _factory.ReadOutcome("g"));
        Assert.Throws<InvalidOperationException>(() => _scopes.Execute(session.Scope, move));
        _factory.ConfigureAndResetBeforeStart("g", new());
        Assert.Null(_factory.ReadOutcome("g"));
        Assert.Null(_factory.ReadCollision("g"));
        Assert.Equal(SubmissionReasons.StaleGeneration,
            Assert.Throws<InvalidOperationException>(() => _scopes.Execute(session.Scope, move)).Message);
        var fresh = _factory.CreateCommandFactory().Create(new("g", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0));
        _scopes.Execute(session.Scope, fresh);
    }

    [Theory]
    [InlineData(18, true)]
    [InlineData(19, false)]
    [InlineData(-1, false)]
    public void FireAtRangeBoundaryReportsHitOrMiss(int x, bool hit)
    {
        var game = new GameOptions { Id = "g", Objects = [Fighter("ship-2", 0), Fighter("ship-1", x, 20)] };
        var session = _factory.Create(game);
        _scopes.Execute(session.Scope, new ActionCommand(() =>
        {
            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", "ship-2");
            Ioc.Resolve<ICommand>("Ship.Fire", obj).Execute();
        }));
        var shot = _factory.ReadLastShot("g")!;
        Assert.Equal(new[] { 18, 0 }, shot.To);
        Assert.Equal(hit ? "ship-1" : null, shot.HitShipId);
        Assert.Equal(hit ? 0 : (int?)null, shot.RemainingHealth);
        Assert.Equal(hit ? "lost" : null, _factory.ReadOutcome("g")?.Status);
    }

    [Fact]
    public void InvalidSetupCannotReplaceExistingRulesOrReviveDestroyedShip()
    {
        Assert.Empty(_factory.ReadObjectIds("g"));
        Assert.Null(_factory.ReadLastShot("g"));
        Assert.Null(_factory.ReadCollision("g"));
        Assert.Throws<KeyNotFoundException>(() => _factory.ConfigureAndResetBeforeStart("g", null));
        Assert.Throws<InvalidOperationException>(() => _factory.ValidateCommandArguments("g", "Move", default));
        var ship = Fighter("ship-1", 0, 0);
        var game = new GameOptions { Id = "g", Objects = [ship] };
        Assert.Throws<ArgumentException>(() => _factory.Create(game, new(MaxStep: 0), null));
        ship.AngleVelocity = [0, 8];
        Assert.Throws<ArgumentException>(() => _factory.Create(game));
        ship.AngleVelocity = null;
        var session = _factory.Create(game);
        Assert.Equal("ship-1", Assert.Single(_factory.ReadObjectIds("g")));
        var original = _factory.ReadRules("g");
        Assert.Throws<ArgumentException>(() => _factory.ConfigureAndResetBeforeStart("g", new(MaxStep: -1)));
        Assert.Same(original, _factory.ReadRules("g"));
        var move = _factory.CreateCommandFactory().Create(new("g", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0));
        Assert.Throws<CommandException>(() => _scopes.Execute(session.Scope, move));
    }
}

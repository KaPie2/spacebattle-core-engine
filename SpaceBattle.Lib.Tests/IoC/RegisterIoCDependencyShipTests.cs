using App;
using Xunit;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public class RegisterIoCDependencyShipTests : IDisposable
{
    public RegisterIoCDependencyShipTests()
    {
        new App.Scopes.InitCommand().Execute();
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
        var scope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope).Execute();
    }

    public void Dispose()
    {
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    [Theory]
    [InlineData("Ship.TurnLeft", 8, 45, 1)]
    [InlineData("Ship.TurnRight", 8, 45, 7)]
    [InlineData("Ship.TurnLeft", 12, 90, 3)]
    [InlineData("Ship.TurnRight", 360, 45, 315)]
    [InlineData("Ship.TurnLeft", 36000000, 270, 27000000)]
    public void ExplicitTurnUsesDegreesAndPreservesRotationStep(string key, int scale, int degrees, int expected)
    {
        new RegisterIoCDependencyShip().Execute();
        var ship = new Ship("s", new(0, 0), new(1, 0), new([0, scale]), 10, 1, new([2, scale]));
        Ioc.Resolve<ICommand>(key, ship, new Dictionary<string, object> { ["degrees"] = degrees }).Execute();
        Assert.Equal(expected, ship.Angle.Degrees);
        Ioc.Resolve<ICommand>("Ship.TurnRight", ship).Execute();
        Assert.Equal(new Angle([expected - 2, scale]), ship.Angle);
    }

    [Fact]
    public void ExplicitTurnRejectsFractionalStepsBeforeChangingMotion()
    {
        new RegisterIoCDependencyShip { VelocityForHeading = ShipHeadingMath.AlongHeading }.Execute();
        var ship = new Ship("s", new(0, 0), new(2, 0), new([0, 8]), 10, 1);
        var turn = Ioc.Resolve<ICommand>("Ship.TurnLeft", ship, new Dictionary<string, object> { ["degrees"] = 30 });
        Assert.Throws<CommandException>(turn.Execute);
        Assert.Equal(0, ship.Angle.Degrees);
        Assert.Equal(new NVector(2, 0), ship.Velocity);
        Assert.Equal(2d, ship.Speed);
    }

    [Fact]
    public void FractionalSpeedSurvivesAlignmentBoostBrakeAndShipJson()
    {
        new RegisterIoCDependencyShip { VelocityForHeading = ShipHeadingMath.AlongHeading }.Execute();
        var ship = new Ship("s", new(0, 0), new(1, 1), new([0, 8]), 0, 0, new([1, 8]));
        Ioc.Resolve<ICommand>("Ship.AlignVelocity", ship).Execute();
        Assert.Equal(new NVector(1, 0), ship.Velocity);
        ship = Ship.FromJson(ship.ToJson());
        Assert.Equal(Math.Sqrt(2), ship.Speed);
        Ioc.Resolve<ICommand>("Ship.Boost", ship).Execute();
        Assert.Equal(Math.Sqrt(2) + 1, ship.Speed);
        Ioc.Resolve<ICommand>("Ship.Brake", ship).Execute();
        Ioc.Resolve<ICommand>("Ship.Rotate", ship).Execute();
        Assert.Equal(Math.Sqrt(2), ship.Speed, 12);
        Assert.Equal(new NVector(1, 1), ship.Velocity);
    }

    [Fact]
    public void RegisterIoCDependencyShip_RegistersAllStrategiesSuccessfully()
    {
        new RegisterIoCDependencyTransaction().Execute();
        new RegisterIoCDependencyShip().Execute();

        var shipWithAngVel = Ioc.Resolve<Ship>(
            "Ship.Create",
            "ship-ang",
            new NVector(0, 0),
            new NVector(1, 1),
            new Angle(new int[] { 0, 360 }),
            50,
            5,
            new Angle(new int[] { 15, 360 })
        );
        Assert.Equal(new Angle(new int[] { 15, 360 }), shipWithAngVel.AngleVelocity);

        var ship = Ioc.Resolve<Ship>(
            "Ship.Create",
            "ship-ioc",
            new NVector(1, 2),
            new NVector(3, 4),
            new Angle(new int[] { 1, 8 }),
            100,
            10,
            new Angle(new int[] { 2, 8 })
        );
        Assert.NotNull(ship);
        Assert.Equal("ship-ioc", ship.Id);

        // Ship.Move
        var moveCmd = Ioc.Resolve<ICommand>("Ship.Move", ship);
        moveCmd.Execute();
        Assert.Equal(new NVector(4, 6), ship.Position);
        Assert.Equal(90, ship.FuelLevel);

        // Ship.Rotate
        var rotateCmd = Ioc.Resolve<ICommand>("Ship.Rotate", ship);
        rotateCmd.Execute();
        Assert.Equal(new Angle(new int[] { 3, 8 }), ship.Angle);

        // Ship.Move и Ship.Rotate через словарь состояния с Transaction.Manager
        var state = new UObject(new Dictionary<string, object>(StringComparer.Ordinal) { ["Ship"] = ship });
        Ioc.Resolve<ICommand>("Ship.Move", state).Execute();
        Assert.Equal(new NVector(7, 10), ship.Position);
        Assert.Equal(new NVector(7, 10), state["Position"]);
        Assert.Equal(80, ship.FuelLevel);
        Assert.Equal(80, state["FuelLevel"]);

        Ioc.Resolve<ICommand>("Ship.Rotate", state).Execute();
        Assert.Equal(new Angle(new int[] { 5, 8 }), ship.Angle);
        Assert.Equal(new Angle(new int[] { 5, 8 }), state["Angle"]);

        // Откат Ship.Rotate при несовместимом знаменателе
        ship.AngleVelocity = new Angle(new int[] { 1, 16 });
        Assert.Throws<ArgumentException>(() => Ioc.Resolve<ICommand>("Ship.Rotate", state).Execute());
        Assert.Equal(new Angle(new int[] { 5, 8 }), ship.Angle);
        Assert.Equal(new Angle(new int[] { 5, 8 }), state["Angle"]);

        // Ошибка при неверном аргументе
        Assert.Throws<ArgumentException>(() => Ioc.Resolve<ICommand>("Ship.Move"));
        Assert.Throws<ArgumentException>(() => Ioc.Resolve<ICommand>("Ship.Move", "not-a-ship"));
        Assert.Throws<ArgumentException>(() => Ioc.Resolve<ICommand>("Ship.Rotate", new Dictionary<string, object>()));

        // Snapshots & JSON
        var snapshot = Ioc.Resolve<ShipSnapshot>("Ship.CreateSnapshot", ship);
        Assert.Equal("ship-ioc", snapshot.ShipId);

        var restoredFromSnapshot = Ioc.Resolve<Ship>("Ship.FromSnapshot", snapshot);
        Assert.Equal(ship.Position, restoredFromSnapshot.Position);

        var json = Ioc.Resolve<string>("Ship.ToJson", ship);
        Assert.Contains("ship-ioc", json);

        var restoredFromJson = Ioc.Resolve<Ship>("Ship.FromJson", json);
        Assert.Equal(ship.Position, restoredFromJson.Position);
    }

    [Fact]
    public void RegisterIoCDependencyShip_FallbackWithoutRegisteredTransactionManager_StillExecutes()
    {
        new RegisterIoCDependencyShip().Execute();

        var ship = Ioc.Resolve<Ship>(
            "Ship.Create",
            "ship-fallback",
            new NVector(0, 0),
            new NVector(2, 3),
            new Angle(new int[] { 0, 8 }),
            20,
            5);

        Ioc.Resolve<ICommand>("Ship.Move", ship).Execute();

        Assert.Equal(new NVector(2, 3), ship.Position);
        Assert.Equal(15, ship.FuelLevel);
        Assert.Equal(2, ship.DomainEvents.Count);
    }
}

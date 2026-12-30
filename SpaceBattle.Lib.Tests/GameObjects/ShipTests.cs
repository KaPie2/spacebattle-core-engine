using Xunit;

namespace SpaceBattle.Lib.Tests;

public class ShipTests
{
    [Fact]
    public void Ship_Constructor_InitializesPropertiesCorrectly()
    {
        var pos = new NVector(10, 20);
        var vel = new NVector(1, 2);
        var dir = new Angle(new int[] { 45, 360 });
        var angVel = new Angle(new int[] { 5, 360 });
        var ship = new Ship("ship-42", pos, vel, dir, 100, 10, angVel);

        Assert.Equal("ship-42", ship.Id);
        Assert.Equal(pos, ship.Position);
        Assert.Equal(vel, ship.Velocity);
        Assert.Equal(dir, ship.Angle);
        Assert.Equal(angVel, ship.AngleVelocity);
        Assert.Equal(100, ship.FuelLevel);
        Assert.Equal(10, ship.FuelConsumption);
        Assert.Empty(ship.DomainEvents);
    }

    [Fact]
    public void Ship_Constructor_ThrowsOnNullOrNegativeArguments()
    {
        var pos = new NVector(10, 20);
        var vel = new NVector(1, 2);
        var dir = new Angle(new int[] { 45, 360 });

        Assert.Throws<ArgumentNullException>(() => new Ship(null!, pos, vel, dir, 100, 10));
        Assert.Throws<ArgumentNullException>(() => new Ship("ship-1", null!, vel, dir, 100, 10));
        Assert.Throws<ArgumentNullException>(() => new Ship("ship-1", pos, null!, dir, 100, 10));
        Assert.Throws<ArgumentNullException>(() => new Ship("ship-1", pos, vel, null!, 100, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Ship("ship-1", pos, vel, dir, -1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Ship("ship-1", pos, vel, dir, 100, -1));
        Assert.Throws<ArgumentException>(() => new Ship("ship-1", pos, new NVector(1, 2, 3), dir, 100, 10));
    }

    [Fact]
    public void Ship_Setters_ValidateInvariants()
    {
        var ship = new Ship("ship-1", new NVector(0, 0), new NVector(1, 1), new Angle(new int[] { 0, 360 }), 50, 5);

        ship.Position = new NVector(5, 5);
        Assert.Equal(new NVector(5, 5), ship.Position);

        ship.Velocity = new NVector(2, 2);
        Assert.Equal(new NVector(2, 2), ship.Velocity);

        ship.Angle = new Angle(new int[] { 90, 360 });
        Assert.Equal(new Angle(new int[] { 90, 360 }), ship.Angle);

        ship.AngleVelocity = new Angle(new int[] { 10, 360 });
        Assert.Equal(new Angle(new int[] { 10, 360 }), ship.AngleVelocity);

        ship.FuelLevel = 30;
        Assert.Equal(30, ship.FuelLevel);

        ship.FuelConsumption = 8;
        Assert.Equal(8, ship.FuelConsumption);

        Assert.Throws<ArgumentNullException>(() => ship.Position = null!);
        Assert.Throws<ArgumentNullException>(() => ship.Velocity = null!);
        Assert.Throws<ArgumentException>(() => ship.Position = new NVector(1, 2, 3));
        Assert.Throws<ArgumentException>(() => ship.Velocity = new NVector(1, 2, 3));
        Assert.Throws<ArgumentNullException>(() => ship.Angle = null!);
        Assert.Throws<ArgumentNullException>(() => ship.AngleVelocity = null!);
        Assert.Throws<ArgumentOutOfRangeException>(() => ship.FuelLevel = -5);
        Assert.Throws<ArgumentOutOfRangeException>(() => ship.FuelConsumption = -2);
    }

    [Fact]
    public void Ship_Move_SufficientFuel_UpdatesStateAndEmitsEvents()
    {
        var initialPos = new NVector(10, 20);
        var vel = new NVector(3, 4);
        var ship = new Ship("ship-alpha", initialPos, vel, new Angle(new int[] { 0, 360 }), 50, 15);

        ship.Move();

        var expectedPos = new NVector(13, 24);
        Assert.Equal(expectedPos, ship.Position);
        Assert.Equal(35, ship.FuelLevel);

        Assert.Equal(2, ship.DomainEvents.Count);

        var posEvent = Assert.IsType<PositionChangedEvent>(ship.DomainEvents[0]);
        Assert.Equal("ship-alpha", posEvent.ShipId);
        Assert.Equal(initialPos, posEvent.OldPosition);
        Assert.Equal(expectedPos, posEvent.NewPosition);

        var fuelEvent = Assert.IsType<FuelBurnedEvent>(ship.DomainEvents[1]);
        Assert.Equal("ship-alpha", fuelEvent.ShipId);
        Assert.Equal(35, fuelEvent.RemainingFuel);
        Assert.Equal(15, fuelEvent.BurnedAmount);

        ship.ClearDomainEvents();
        Assert.Empty(ship.DomainEvents);
    }

    [Fact]
    public void Ship_Move_InsufficientFuel_ThrowsExceptionAndStateUnchanged()
    {
        var initialPos = new NVector(10, 20);
        var vel = new NVector(3, 4);
        var ship = new Ship("ship-beta", initialPos, vel, new Angle(new int[] { 0, 360 }), 5, 10);

        var ex = Assert.Throws<InvalidOperationException>(() => ship.Move());
        Assert.Contains("Недостаточно топлива", ex.Message);

        Assert.Equal(initialPos, ship.Position);
        Assert.Equal(5, ship.FuelLevel);
        Assert.Empty(ship.DomainEvents);
    }

    [Fact]
    public void Ship_SnapshotAndJson_SerializesAndRestoresCorrectly()
    {
        var ship = new Ship(
            "ship-gamma",
            new NVector(100, 200),
            new NVector(5, -5),
            new Angle(new int[] { 90, 360 }),
            75,
            12,
            new Angle(new int[] { 15, 360 })
        );

        var snapshot = ship.CreateSnapshot();
        Assert.Equal("ship-gamma", snapshot.ShipId);
        Assert.Equal(new int[] { 100, 200 }, snapshot.Position);
        Assert.Equal(new int[] { 5, -5 }, snapshot.Velocity);
        Assert.Equal(new int[] { 90, 360 }, snapshot.Direction);
        Assert.Equal(new int[] { 15, 360 }, snapshot.AngleVelocity);
        Assert.Equal(75, snapshot.FuelLevel);
        Assert.Equal(12, snapshot.FuelConsumption);

        var json = ship.ToJson();
        Assert.False(string.IsNullOrWhiteSpace(json));

        var restored = Ship.FromJson(json);
        Assert.Equal(ship.Id, restored.Id);
        Assert.Equal(ship.Position, restored.Position);
        Assert.Equal(ship.Velocity, restored.Velocity);
        Assert.Equal(ship.Angle, restored.Angle);
        Assert.Equal(ship.AngleVelocity, restored.AngleVelocity);
        Assert.Equal(ship.FuelLevel, restored.FuelLevel);
        Assert.Equal(ship.FuelConsumption, restored.FuelConsumption);

        // Следующая команда на восстановленном корабле
        restored.Move();
        Assert.Equal(new NVector(105, 195), restored.Position);
        Assert.Equal(63, restored.FuelLevel);
        Assert.NotEmpty(restored.DomainEvents);
    }

    [Fact]
    public void Ship_Move_ExactFuelBoundary_SucceedsOnceAndRejectsNextMoveWithoutMutation()
    {
        var ship = new Ship("ship-exact", new NVector(1, 2), new NVector(4, 6), new Angle(new int[] { 0, 360 }), 10, 10);

        ship.Move();

        Assert.Equal(new NVector(5, 8), ship.Position);
        Assert.Equal(0, ship.FuelLevel);
        Assert.Equal(2, ship.DomainEvents.Count);

        Assert.Throws<InvalidOperationException>(() => ship.Move());

        Assert.Equal(new NVector(5, 8), ship.Position);
        Assert.Equal(0, ship.FuelLevel);
        Assert.Equal(2, ship.DomainEvents.Count);
    }

    [Fact]
    public void Ship_FromJson_ThrowsOnInvalidJson()
    {
        Assert.Throws<ArgumentException>(() => Ship.FromJson(""));
        Assert.Throws<ArgumentException>(() => Ship.FromJson("   "));
        Assert.Throws<InvalidOperationException>(() => Ship.FromJson("null"));
        Assert.Throws<ArgumentNullException>(() => Ship.FromSnapshot(null!));
        Assert.Throws<ArgumentException>(() => Ship.FromSnapshot(new ShipSnapshot { Position = null!, Velocity = new[] { 1 }, Direction = new[] { 0, 8 } }));
        Assert.Throws<ArgumentException>(() => Ship.FromSnapshot(new ShipSnapshot { Position = new[] { 1 }, Velocity = null!, Direction = new[] { 0, 8 } }));
        Assert.Throws<ArgumentException>(() => Ship.FromSnapshot(new ShipSnapshot { Position = new[] { 1 }, Velocity = new[] { 1 }, Direction = null! }));
        Assert.Throws<ArgumentException>(() => Ship.FromSnapshot(new ShipSnapshot { Position = new[] { 1 }, Velocity = new[] { 1 }, Direction = new[] { 0 } }));
        Assert.Throws<ArgumentException>(() => Ship.FromSnapshot(new ShipSnapshot { Position = new[] { 1 }, Velocity = new[] { 1 }, Direction = new[] { 0, 8 }, AngleVelocity = new[] { 1 } }));

        var legacyShip = Ship.FromSnapshot(new ShipSnapshot { ShipId = "legacy", Position = new[] { 1, 2 }, Velocity = new[] { 3, 4 }, Direction = new[] { 1, 8 }, FuelLevel = 10, FuelConsumption = 2 });
        Assert.Equal(new Angle(new int[] { 0, 8 }), legacyShip.AngleVelocity);
    }

    [Fact]
    public void Ship_WorksWithMoveCommandAndRotateCommand()
    {
        var ship = new Ship(
            "ship-lsp",
            new NVector(1, 2),
            new NVector(3, 4),
            new Angle(new int[] { 1, 8 }),
            50,
            5,
            new Angle(new int[] { 2, 8 })
        );

        new MoveCommand(ship).Execute();
        new RotateCommand(ship).Execute();

        Assert.Equal(new NVector(4, 6), ship.Position);
        Assert.Equal(new Angle(new int[] { 3, 8 }), ship.Angle);
    }
}

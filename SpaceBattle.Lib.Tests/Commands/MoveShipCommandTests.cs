using Xunit;

namespace SpaceBattle.Lib.Tests;

public class MoveShipCommandTests
{
    private sealed class InvalidFuelPolicy : IFuelMovePolicy
    {
        public int NextFuelLevel(Ship ship) => -1;
    }

    [Fact]
    public void InvalidFuelResultLeavesExistingProjectionUntouched()
    {
        var ship = new Ship("s1", new NVector(1, 2), new NVector(3, 4), new Angle(new[] { 0, 8 }), 15, 5);
        var state = new UObject { ["FuelLevel"] = 10 };
        var tx = new TransactionManager();
        var command = new MoveShipCommand(ship, tx, state, fuelPolicy: new InvalidFuelPolicy());

        Assert.Throws<ArgumentOutOfRangeException>(command.Execute);
        Assert.Single(state);
        Assert.Equal(10, state["FuelLevel"]);
        Assert.Equal(15, ship.FuelLevel);
        Assert.Equal(new NVector(1, 2), ship.Position);
        Assert.Empty(ship.DomainEvents);
        Assert.False(tx.InTransaction);
    }

    [Fact]
    public void FailedInitializationLeavesEmptyProjectionAndShipUnchanged()
    {
        var ship = new Ship("s1", new NVector(1, 2), new NVector(3, 4), new Angle(new[] { 0, 8 }), 15, 5);
        var state = new FaultingDictionary();
        state.BeforeWrite = key =>
        {
            if (key == "FuelLevel")
            {
                throw new InvalidOperationException();
            }
        };
        var command = new MoveShipCommand(ship, new TransactionManager(), state);

        Assert.Throws<InvalidOperationException>(command.Execute);
        Assert.Empty(state);
        Assert.Equal(15, ship.FuelLevel);
        Assert.Equal(new NVector(1, 2), ship.Position);
        Assert.Empty(ship.DomainEvents);
    }

    [Fact]
    public void FailedFuelWriteRestoresPositionAndAllowsOneSuccessfulRetry()
    {
        var ship = new Ship("s1", new NVector(1, 2), new NVector(3, 4), new Angle(new[] { 0, 8 }), 15, 5);
        var state = new FaultingDictionary();
        var tx = new TransactionManager();
        var failure = new InvalidOperationException();
        var writes = new List<string>();
        var command = new MoveShipCommand(ship, tx, state, beforeCommit: () =>
        {
            state.BeforeWrite = key =>
            {
                writes.Add(key);
                if (writes.Count == 2)
                {
                    throw failure;
                }
            };
        });

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(command.Execute));
        Assert.Equal(new[] { "Position", "FuelLevel" }, writes.Take(2));
        Assert.Equal(new NVector(1, 2), ship.Position);
        Assert.Equal(15, ship.FuelLevel);
        Assert.Equal(ship.Position, state["Position"]);
        Assert.Equal(ship.FuelLevel, state["FuelLevel"]);
        Assert.Empty(ship.DomainEvents);
        Assert.False(tx.InTransaction);
        Assert.Empty(tx.PendingUpdates);

        command.Execute();
        Assert.Equal(new NVector(4, 6), ship.Position);
        Assert.Equal(10, ship.FuelLevel);
        Assert.Equal(ship.Position, state["Position"]);
        Assert.Equal(ship.FuelLevel, state["FuelLevel"]);
        Assert.Equal(2, ship.DomainEvents.Count);
    }

    [Fact]
    public void MoveShipCommand_ThrowsArgumentNullException_WhenArgumentsAreNull()
    {
        var ship = new Ship("s1", new NVector(0, 0), new NVector(1, 1), new Angle(new int[] { 0, 360 }), 10, 1);

        Assert.Throws<ArgumentNullException>(() => new MoveShipCommand(null!));
        Assert.Throws<ArgumentNullException>(() => new MoveShipCommand(ship, null!));
    }

    [Fact]
    public void MoveShipCommand_ExecutesShipMove_AndBurnsFuelOnce()
    {
        var ship = new Ship(
            "ship-cmd",
            new NVector(0, 0),
            new NVector(5, 5),
            new Angle(new int[] { 0, 360 }),
            100,
            20
        );

        var cmd = new MoveShipCommand(ship);
        cmd.Execute();

        Assert.Equal(new NVector(5, 5), ship.Position);
        Assert.Equal(80, ship.FuelLevel);
        Assert.Equal(2, ship.DomainEvents.Count);
    }

    [Fact]
    public void MoveShipCommand_RollsBackStateAndDoesNotPublishEvents_WhenMidTransactionFails()
    {
        var initialPos = new NVector(10, 20);
        var ship = new Ship(
            "ship-tx-fail",
            initialPos,
            new NVector(3, 4),
            new Angle(new int[] { 1, 8 }),
            50,
            10
        );
        var state = new UObject();
        var tx = new TransactionManager();

        var cmd = new MoveShipCommand(
            ship,
            tx,
            state,
            beforeCommit: () => throw new InvalidOperationException("Сбой на середине транзакции."));

        var ex = Assert.Throws<InvalidOperationException>(() => cmd.Execute());
        Assert.Contains("Сбой на середине транзакции", ex.Message);

        Assert.False(tx.InTransaction);
        Assert.Empty(tx.PendingUpdates);
        Assert.Equal(initialPos, ship.Position);
        Assert.Equal(initialPos, state["Position"]);
        Assert.Equal(50, ship.FuelLevel);
        Assert.Equal(50, state["FuelLevel"]);
        Assert.Empty(ship.DomainEvents);
    }

    [Fact]
    public void Ship_AsIFuelable_WorksWithBurnFuelCommand()
    {
        var ship = new Ship("ship-fuel", new NVector(0, 0), new NVector(1, 1), new Angle(new int[] { 0, 8 }), 15, 5);
        new BurnFuelCommand(ship).Execute();
        Assert.Equal(10, ship.FuelLevel);
        Assert.Equal(new NVector(0, 0), ship.Position);
        Assert.Empty(ship.DomainEvents);
    }
}

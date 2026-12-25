using Xunit;

namespace SpaceBattle.Lib.Tests;

public class MoveShipCommandTests
{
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

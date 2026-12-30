namespace SpaceBattle.Lib;

public class MoveShipCommand : ICommand
{
    private readonly Ship _ship;
    private readonly ITransactionManager _transactions;
    private readonly IDictionary<string, object>? _state;
    private readonly Action? _beforeCommit;
    private readonly IFuelMovePolicy _fuelPolicy;
    private readonly IMotionRulePolicy _motionPolicy;

    public MoveShipCommand(Ship ship)
        : this(ship, new TransactionManager())
    {
    }

    public MoveShipCommand(
        Ship ship,
        ITransactionManager transactions,
        IDictionary<string, object>? state = null,
        Action? beforeCommit = null,
        IFuelMovePolicy? fuelPolicy = null,
        IMotionRulePolicy? motionPolicy = null)
    {
        _ship = ship ?? throw new ArgumentNullException(nameof(ship));
        _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
        _state = state;
        _beforeCommit = beforeCommit;
        _fuelPolicy = fuelPolicy ?? new BurnFuelMovePolicy();
        _motionPolicy = motionPolicy ?? new UnboundedMotionPolicy();
    }

    public void Execute()
    {
        var target = _state ?? new Dictionary<string, object>(StringComparer.Ordinal);
        target["Position"] = _ship.Position;
        target["Velocity"] = _ship.Velocity;
        target["Angle"] = _ship.Angle;
        target["AngleVelocity"] = _ship.AngleVelocity;
        target["FuelLevel"] = _ship.FuelLevel;
        target["FuelConsumption"] = _ship.FuelConsumption;

        _transactions.BeginTransaction(target);
        try
        {
            var newPos = _ship.Position + _ship.Velocity;
            _motionPolicy.ValidateMove(_ship.Position, _ship.Velocity, newPos);
            _transactions.SetProperty("Position", newPos);

            var newFuel = _fuelPolicy.NextFuelLevel(_ship);
            _transactions.SetProperty("FuelLevel", newFuel);

            _beforeCommit?.Invoke();

            _transactions.Commit();
            _ship.ApplyTransactionalMove(newPos, newFuel);
        }
        catch
        {
            _transactions.Rollback();
            throw;
        }
    }
}

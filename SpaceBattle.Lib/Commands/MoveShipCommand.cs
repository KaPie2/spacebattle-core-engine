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
        // An empty external projection starts at the ship's pre-move state.
        if (_state is { Count: 0 })
        {
            SaveProjection(target, _ship.Position, _ship.FuelLevel, null);
        }

        var newPos = _ship.Position + _ship.Velocity;
        _motionPolicy.ValidateMove(_ship.Position, _ship.Velocity, newPos);
        var newFuel = _fuelPolicy.NextFuelLevel(_ship);
        ArgumentOutOfRangeException.ThrowIfNegative(newFuel);

        SaveProjection(target, newPos, newFuel, _beforeCommit);
        _ship.ApplyTransactionalMove(newPos, newFuel);
    }

    private void SaveProjection(IDictionary<string, object> target, NVector position, int fuel, Action? beforeCommit)
    {
        _transactions.BeginTransaction(target);
        try
        {
            _transactions.SetProperty("Position", position);
            _transactions.SetProperty("FuelLevel", fuel);
            _transactions.SetProperty("Velocity", _ship.Velocity);
            _transactions.SetProperty("Angle", _ship.Angle);
            _transactions.SetProperty("AngleVelocity", _ship.AngleVelocity);
            _transactions.SetProperty("FuelConsumption", _ship.FuelConsumption);

            beforeCommit?.Invoke();
            _transactions.Commit();
        }
        catch
        {
            _transactions.Rollback();
            throw;
        }
    }
}

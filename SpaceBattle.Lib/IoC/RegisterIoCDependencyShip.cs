using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyShip : ICommand
{
    public Func<NVector, Angle, NVector>? VelocityForHeading { get; init; }

    public void Execute()
    {
        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Create",
            (object[] args) => new Ship(
                args[0],
                (NVector)args[1],
                (NVector)args[2],
                (Angle)args[3],
                (int)args[4],
                (int)args[5],
                args.Length > 6 ? (Angle?)args[6] : null
            )
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Move",
            (object[] args) => CreateMoveCommand(args)
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Rotate",
            (object[] args) => CreateRotateCommand(args)
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.CreateSnapshot",
            (object[] args) => ((Ship)args[0]).CreateSnapshot()
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.FromSnapshot",
            (object[] args) => Ship.FromSnapshot((ShipSnapshot)args[0])
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.ToJson",
            (object[] args) => ((Ship)args[0]).ToJson()
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.FromJson",
            (object[] args) => Ship.FromJson((string)args[0])
        ).Execute();
    }

    private static ICommand CreateMoveCommand(object[] args)
    {
        var (ship, state) = ResolveTarget(args);
        return new MoveShipCommand(ship, TryResolveTransactionManager(), state);
    }

    private ICommand CreateRotateCommand(object[] args)
    {
        var (ship, state) = ResolveTarget(args);
        return state is null
            ? new RotateCommand(ship)
            : new TransactionalRotateCommand(ship, TryResolveTransactionManager(), state, VelocityForHeading);
    }

    private static (Ship Ship, IDictionary<string, object>? State) ResolveTarget(object[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args switch
        {
            [Ship ship, ..] => (ship, null),
            [IDictionary<string, object> state, ..] when state.TryGetValue("Ship", out var backing) && backing is Ship backingShip
                => (backingShip, state),
            _ => throw new ArgumentException("Ожидался объект Ship или словарь с ключом 'Ship'.", nameof(args))
        };
    }

    private static ITransactionManager TryResolveTransactionManager()
    {
        try
        {
            return Ioc.Resolve<ITransactionManager>("Transaction.Manager");
        }
        catch (Exception)
        {
            return new TransactionManager();
        }
    }

    private sealed class TransactionalRotateCommand(
        Ship ship,
        ITransactionManager transactions,
        IDictionary<string, object> state,
        Func<NVector, Angle, NVector>? velocityForHeading) : ICommand
    {
        public void Execute()
        {
            state["Angle"] = ship.Angle;
            state["AngleVelocity"] = ship.AngleVelocity;
            transactions.BeginTransaction(state);
            try
            {
                var nextAngle = ship.Angle + ship.AngleVelocity;
                var velocity = velocityForHeading?.Invoke(ship.Velocity, nextAngle);
                if (velocity is not null)
                {
                    if (velocity.Size != ship.Position.Size)
                        throw new ArgumentException("Incompatible velocity dimensions.");
                    transactions.SetProperty("Velocity", velocity);
                }
                transactions.SetProperty("Angle", nextAngle);
                transactions.Commit();
                ship.Angle = nextAngle;
                if (velocity is not null)
                    ship.Velocity = velocity;
            }
            catch
            {
                transactions.Rollback();
                throw;
            }
        }
    }
}

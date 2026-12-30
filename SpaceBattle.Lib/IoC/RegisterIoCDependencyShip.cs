using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyShip : ICommand
{
    public Func<NVector, Angle, NVector>? VelocityForHeading { get; init; }
    public IFuelMovePolicy? FuelPolicy { get; init; }
    public IMotionRulePolicy? MotionPolicy { get; init; }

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
            (object[] args) => CreateRotateCommand(args, ResolveRotationDelta(args, 1))
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.TurnLeft",
            (object[] args) => CreateRotateCommand(args, ResolveTurnDelta(args, 1))
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.TurnRight",
            (object[] args) => CreateRotateCommand(args, ResolveTurnDelta(args, -1))
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.AlignVelocity",
            (object[] args) => CreateAlignVelocityCommand(args)
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Boost",
            (object[] args) => CreateSpeedChangeCommand(args, 1)
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Brake",
            (object[] args) => CreateSpeedChangeCommand(args, -1)
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Refuel",
            (object[] args) => CreateRefuelCommand(args)
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Ship.Fire",
            (object[] args) => CreateFireCommand(args)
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

    private ICommand CreateMoveCommand(object[] args)
    {
        var (ship, state) = ResolveTarget(args);
        return new MoveShipCommand(ship, TryResolveTransactionManager(), state, null, FuelPolicy, MotionPolicy);
    }

    private ICommand CreateRotateCommand(object[] args, Func<Ship, Angle> computeDelta)
    {
        var (ship, state) = ResolveTarget(args);
        return state is null
            ? new RotateCommand(ship)
            : new TransactionalRotateCommand(ship, TryResolveTransactionManager(), state, VelocityForHeading, computeDelta);
    }

    private static ICommand CreateAlignVelocityCommand(object[] args)
    {
        var (ship, state) = ResolveTarget(args);
        return new TransactionalVelocityCommand(ship, TryResolveTransactionManager(), state,
            s => ShipHeadingMath.AlongHeading(s.Velocity, s.Angle));
    }

    private static ICommand CreateSpeedChangeCommand(object[] args, int sign)
    {
        var (ship, state) = ResolveTarget(args);
        var delta = ResolveIntArg(args, "delta", 1);
        return new TransactionalVelocityCommand(ship, TryResolveTransactionManager(), state, s =>
        {
            if (s.Velocity.Size != 2)
                throw new ArgumentException("Speed change requires a 2D velocity.");

            var speed = Math.Sqrt((double)s.Velocity[0] * s.Velocity[0] + (double)s.Velocity[1] * s.Velocity[1]);
            var nextSpeed = Math.Max(0, checked((int)Math.Round(speed)) + sign * delta);
            var heading = speed > 0 ? HeadingFromVelocity(s.Velocity, s.Angle.Denominator) : s.Angle;
            return ShipHeadingMath.VectorForSpeed(nextSpeed, heading);
        });
    }

    private static Angle HeadingFromVelocity(NVector velocity, int denominator)
    {
        var degrees = Math.Atan2(velocity[1], velocity[0]) * denominator / Math.Tau;
        return new Angle([checked((int)Math.Round(degrees)), denominator]);
    }

    private static ICommand CreateRefuelCommand(object[] args)
    {
        var (ship, state) = ResolveTarget(args);
        var amount = ResolveIntArg(args, "amount", 10);
        return new TransactionalRefuelCommand(ship, TryResolveTransactionManager(), state, amount);
    }

    private static ICommand CreateFireCommand(object[] args)
    {
        var (ship, _) = ResolveTarget(args);
        var damage = ResolveIntArg(args, "damage", 25);
        var range = ResolveIntArg(args, "range", 18);
        return new TransactionalFireCommand(ship, TryResolveTransactionManager(), damage, range);
    }

    private static Func<Ship, Angle> ResolveRotationDelta(object[] args, int sign) =>
        ship => new Angle([sign * ship.AngleVelocity.Degrees, ship.AngleVelocity.Denominator]);

    private static Func<Ship, Angle> ResolveTurnDelta(object[] args, int sign)
    {
        var explicitDegrees = TryResolveIntArg(args, "degrees");
        return explicitDegrees is { } degrees
            ? ship => new Angle([sign * degrees, ship.Angle.Denominator])
            : ResolveRotationDelta(args, sign);
    }

    private static int? TryResolveIntArg(object[] args, string key) =>
        args.Length > 1 && args[1] is IReadOnlyDictionary<string, object> dict && dict.TryGetValue(key, out var raw)
            ? Convert.ToInt32(raw)
            : null;

    private static int ResolveIntArg(object[] args, string key, int fallback) =>
        TryResolveIntArg(args, key) ?? fallback;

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
        Func<NVector, Angle, NVector>? velocityForHeading,
        Func<Ship, Angle> computeDelta) : ICommand
    {
        public void Execute()
        {
            var delta = computeDelta(ship);
            state["Angle"] = ship.Angle;
            state["AngleVelocity"] = delta;
            transactions.BeginTransaction(state);
            try
            {
                var nextAngle = ship.Angle + delta;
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

    private sealed class TransactionalVelocityCommand(
        Ship ship,
        ITransactionManager transactions,
        IDictionary<string, object>? state,
        Func<Ship, NVector> nextVelocity) : ICommand
    {
        public void Execute()
        {
            var target = state ?? new Dictionary<string, object>(StringComparer.Ordinal);
            target["Velocity"] = ship.Velocity;
            transactions.BeginTransaction(target);
            try
            {
                var updated = nextVelocity(ship);
                if (updated.Size != ship.Position.Size)
                    throw new ArgumentException("Incompatible velocity dimensions.");

                transactions.SetProperty("Velocity", updated);
                transactions.Commit();
                ship.Velocity = updated;
            }
            catch
            {
                transactions.Rollback();
                throw;
            }
        }
    }

    private sealed class TransactionalRefuelCommand(
        Ship ship,
        ITransactionManager transactions,
        IDictionary<string, object>? state,
        int amount) : ICommand
    {
        public void Execute()
        {
            if (amount <= 0)
                throw new ArgumentOutOfRangeException(nameof(amount), "Refuel amount must be positive.");

            var target = state ?? new Dictionary<string, object>(StringComparer.Ordinal);
            target["FuelLevel"] = ship.FuelLevel;
            transactions.BeginTransaction(target);
            try
            {
                var nextFuel = checked(ship.FuelLevel + amount);
                transactions.SetProperty("FuelLevel", nextFuel);
                transactions.Commit();
                ship.FuelLevel = nextFuel;
            }
            catch
            {
                transactions.Rollback();
                throw;
            }
        }
    }

    private sealed class TransactionalFireCommand(
        Ship shooter,
        ITransactionManager transactions,
        int damage,
        int range) : ICommand
    {
        public void Execute()
        {
            if (damage <= 0 || range <= 0)
                throw new ArgumentOutOfRangeException(nameof(damage), "Fire damage and range must be positive.");

            var objects = TryResolveGameObjects();
            var candidates = objects?.Values
                .Select(dict => dict.TryGetValue("Ship", out var s) ? s as Ship : null)
                .Where(s => s is not null)
                .Cast<Ship>()
                .ToArray() ?? Array.Empty<Ship>();

            var (hitTarget, endpoint) = ShipHeadingMath.FindBeamTarget(shooter, candidates, range);
            var hitState = hitTarget is not null && objects is not null &&
                objects.TryGetValue(hitTarget.Id.ToString() ?? string.Empty, out var dict)
                ? dict
                : null;

            if (hitTarget is not null)
            {
                var txTarget = hitState ?? new Dictionary<string, object>(StringComparer.Ordinal);
                txTarget["Health"] = hitTarget.Health;
                transactions.BeginTransaction(txTarget);
                try
                {
                    var nextHealth = Math.Max(0, hitTarget.Health - damage);
                    transactions.SetProperty("Health", nextHealth);
                    transactions.Commit();
                    hitTarget.Health = nextHealth;
                }
                catch
                {
                    transactions.Rollback();
                    throw;
                }
            }

            var from = shooter.Position.Size >= 2
                ? new[] { shooter.Position[0], shooter.Position[1] }
                : Array.Empty<int>();
            TryNotifyShot(shooter, from, endpoint, hitTarget, damage);
        }

        private static IReadOnlyDictionary<string, IDictionary<string, object>>? TryResolveGameObjects()
        {
            try
            {
                return Ioc.Resolve<IReadOnlyDictionary<string, IDictionary<string, object>>>("Game.Objects");
            }
            catch
            {
                return null;
            }
        }

        private static void TryNotifyShot(Ship shooter, int[] from, int[] to, Ship? hitTarget, int damage)
        {
            try
            {
                Ioc.Resolve<ICommand>("Commands.ShotHandler", shooter, from, to, hitTarget!, damage).Execute();
            }
            catch
            {
                // ShotHandler is optional outside server sessions.
            }
        }
    }
}

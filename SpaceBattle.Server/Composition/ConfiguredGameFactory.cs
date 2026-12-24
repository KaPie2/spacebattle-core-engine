using System.Text.Json;
using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Server;

/// <summary>Creates configured game sessions with Ship aggregates and allowed network command factories.</summary>
public sealed class ConfiguredGameFactory
{
    private readonly IGameScopeFactory _scopes;
    private readonly Action<string> _log;
    private readonly Dictionary<string, HashSet<string>> _objectIds = new(StringComparer.Ordinal);

    public ConfiguredGameFactory(IGameScopeFactory scopes, Action<string> log)
    {
        _scopes = scopes;
        _log = log;
    }

    public GameSession Create(GameOptions options)
    {
        var ships = new Dictionary<string, Ship>(StringComparer.Ordinal);
        var objects = new Dictionary<string, IDictionary<string, object>>(StringComparer.Ordinal);

        foreach (var item in options.Objects)
        {
            var direction = new Angle(item.Direction ?? [0, 360]);
            var angleVelocity = item.AngleVelocity is not null
                ? new Angle(item.AngleVelocity)
                : new Angle([0, direction.Denominator]);
            var ship = new Ship(
                item.Id,
                new NVector(item.Position),
                new NVector(item.Velocity),
                direction,
                item.FuelLevel ?? 0,
                item.FuelConsumption ?? 0,
                angleVelocity);

            ships.Add(item.Id, ship);
            objects.Add(item.Id, new UObject(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["Position"] = ship.Position,
                ["Velocity"] = ship.Velocity,
                ["Angle"] = ship.Angle,
                ["AngleVelocity"] = ship.AngleVelocity,
                ["FuelLevel"] = ship.FuelLevel,
                ["FuelConsumption"] = ship.FuelConsumption,
                ["Ship"] = ship
            }));
        }

        _objectIds.Add(options.Id, objects.Keys.ToHashSet(StringComparer.Ordinal));
        var scope = _scopes.Create();
        _scopes.Execute(scope, new CallbackCommand(() =>
        {
            new RegisterAdapterCommand<IMovingObject>().Execute();
            new RegisterIoCDependencyTransaction().Execute();
            new RegisterIoCDependencyBurnFuelCommand().Execute();
            new RegisterIoCDependencyShip().Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Position"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Velocity"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                    ((IDictionary<string, object>)args[0])["Position"] = (NVector)args[1]))).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.MoveCommand",
                (Func<object[], object>)(args => Ioc.Resolve<ICommand>("Ship.Move", args[0]))).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.RotateCommand",
                (Func<object[], object>)(args => Ioc.Resolve<ICommand>("Ship.Rotate", args[0]))).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Object",
                (Func<object[], object>)(args => objects[(string)args[0]])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Ship",
                (Func<object[], object>)(args => ships[(string)args[0]])).Execute();
        }));
        return new GameSession(options.Id, scope);
    }

    public IGameCommandFactory CreateCommandFactory() => new RegisteredGameCommandFactory(
        new Dictionary<string, Func<CommandRequestDto, ICommand>>(StringComparer.Ordinal)
        {
            ["Move"] = PrepareMove,
            ["Rotate"] = PrepareRotate
        });

    private string ReadObjectId(CommandRequestDto request)
    {
        if (request.Arguments.ValueKind != JsonValueKind.Object ||
            !request.Arguments.TryGetProperty("objectId", out var value) ||
            value.ValueKind != JsonValueKind.String || value.GetString() is not { } objectId ||
            !_objectIds[request.GameId].Contains(objectId))
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        return objectId;
    }

    private ICommand PrepareMove(CommandRequestDto request)
    {
        var objectId = ReadObjectId(request);

        // Only immutable IDs cross the HTTP/worker boundary. IoC is accessed during Execute.
        return new CallbackCommand(() =>
        {
            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", objectId);
            Ioc.Resolve<ICommand>("Commands.MoveCommand", obj).Execute();
            var ship = (Ship)obj["Ship"];
            var position = ship.Position;
            _log($"Executed Move: game={request.GameId}, object={objectId}, commandId={request.CommandId}, " +
                $"position=[{string.Join(",", Enumerable.Range(0, position.Size).Select(index => position[index]))}], fuel={ship.FuelLevel}");
        });
    }

    private ICommand PrepareRotate(CommandRequestDto request)
    {
        var objectId = ReadObjectId(request);

        return new CallbackCommand(() =>
        {
            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", objectId);
            Ioc.Resolve<ICommand>("Commands.RotateCommand", obj).Execute();
            var ship = (Ship)obj["Ship"];
            _log($"Executed Rotate: game={request.GameId}, object={objectId}, commandId={request.CommandId}, " +
                $"angle=[{ship.Angle.Degrees},{ship.Angle.Denominator}]");
        });
    }

    private sealed class CallbackCommand(Action action) : ICommand, App.ICommand
    {
        public void Execute() => action();
    }
}

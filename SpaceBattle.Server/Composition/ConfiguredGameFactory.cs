using System.Collections.Concurrent;
using System.Text.Json;
using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Server;

/// <summary>Creates configured game sessions with Ship aggregates and allowed network command factories.</summary>
public sealed class ConfiguredGameFactory
{
    public bool FollowHeading { get; init; }

    private static NVector AlongHeading(NVector velocity, Angle heading)
    {
        if (velocity.Size != 2)
            throw new ArgumentException("Following the heading requires a 2D velocity.");

        var speed = Math.Sqrt((double)velocity[0] * velocity[0] + (double)velocity[1] * velocity[1]);
        var radians = Math.Tau * heading.Degrees / heading.Denominator;
        return new NVector(checked((int)Math.Round(speed * Math.Cos(radians))),
            checked((int)Math.Round(speed * Math.Sin(radians))));
    }

    private readonly IGameScopeFactory _scopes;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IDictionary<string, object>>> _objects = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HashSet<string>> _objectIds = new(StringComparer.Ordinal);

    public ConfiguredGameFactory(IGameScopeFactory scopes, Action<string> log)
    {
        _scopes = scopes;
        _log = log;
    }

    public GameSession Create(GameOptions options)
    {
        var objects = new Dictionary<string, IDictionary<string, object>>(StringComparer.Ordinal);
        foreach (var item in options.Objects)
        {
            var direction = new Angle(item.Direction ?? [0, 360]);
            objects.Add(item.Id, new UObject(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["Position"] = new NVector(item.Position),
                ["Velocity"] = new NVector(item.Velocity),
                ["Angle"] = direction,
                ["AngleVelocity"] = new Angle(item.AngleVelocity ?? [0, direction.Denominator]),
                ["FuelLevel"] = item.FuelLevel ?? 0,
                ["FuelConsumption"] = item.FuelConsumption ?? 0
            }));
        }
        var scope = _scopes.Create();
        Attach(options.Id, scope, objects);
        return new GameSession(options.Id, scope);
    }

    // Restored sessions already have a scope and a Game.Object lookup.
    public void Attach(string gameId, object scope, IReadOnlyDictionary<string, IDictionary<string, object>> objects,
        bool registerObjectLookup = true)
    {
        foreach (var (id, values) in objects)
        {
            var direction = (Angle)values["Angle"];
            var rotation = (Angle)values["AngleVelocity"];
            if (direction.Denominator <= 0 || direction.Denominator != rotation.Denominator)
                throw new ArgumentException("Direction and angular velocity need the same positive denominator.");
            values.Add("Ship", new Ship(id, (NVector)values["Position"], (NVector)values["Velocity"],
                direction, (int)values["FuelLevel"], (int)values["FuelConsumption"], rotation));
        }
        _scopes.Execute(scope, new CallbackCommand(() =>
        {
            new RegisterAdapterCommand<IMovingObject>().Execute();
            new RegisterIoCDependencyTransaction().Execute();
            new RegisterIoCDependencyBurnFuelCommand().Execute();
            new RegisterIoCDependencyShip { VelocityForHeading = FollowHeading ? AlongHeading : null }.Execute();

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
            if (registerObjectLookup)
                Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Object",
                    (Func<object[], object>)(args => objects[(string)args[0]])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Ship",
                (Func<object[], object>)(args => objects[(string)args[0]]["Ship"])).Execute();
        }));
        if (!_objects.TryAdd(gameId, objects)) throw new InvalidOperationException("Duplicate game.");
        _objectIds[gameId] = objects.Keys.ToHashSet(StringComparer.Ordinal);
        Publish(gameId);
    }

    internal void Detach(string id)
    {
        _objectIds.TryRemove(id, out _);
        _objects.TryRemove(id, out _);
        _published.TryRemove(id, out _);
    }

    internal GameStateSnapshotDto CaptureDrained(string id) =>
        new(_objects[id].Values.Select(CaptureShip).ToArray(), []);

    private readonly ConcurrentDictionary<string, JsonElement> _published = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Called during setup or by the exclusive executor, never from a GET handler.
    public void Publish(string id)
    {
        var ships = _objects[id].Select(pair => CaptureShip(pair.Value)).ToArray();
        _published[id] = JsonSerializer.SerializeToElement(ships, JsonOptions);
    }

    private static GameObjectSnapshotDto CaptureShip(IDictionary<string, object> values)
    {
        var ship = ((Ship)values["Ship"]).CreateSnapshot();
        var velocity = ship.AngleVelocity!;
        if (ship.Direction[1] != velocity[1])
            throw new InvalidOperationException("Incompatible angle units.");
        return new(ship.ShipId, ship.Position, ship.Velocity, ship.Direction[0], velocity[0],
            ship.FuelLevel, ship.FuelConsumption, ship.Direction[1]);
    }

    public JsonElement ReadShips(string id) => _published[id];

    public ServerSnapshotDto CaptureStopped(IReadOnlyList<GameOptions> games,
        IReadOnlyDictionary<string, string> routes, long generation)
    {
        var builder = new ServerSnapshotDocumentBuilder();
        builder.BeginServer(ServerSnapshotReader.SupportedFormatVersion, generation);
        foreach (var game in games)
        {
            builder.BeginGame(game.Id, game.Generation, routes[game.Id]);
            foreach (var (id, values) in _objects[game.Id])
                builder.AddObject(CaptureShip(values));
            builder.EndGame();
        }
        builder.EndServer();
        return builder.Build();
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

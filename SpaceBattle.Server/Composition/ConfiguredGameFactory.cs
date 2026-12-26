using System.Collections.Concurrent;
using System.Text.Json;
using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Server;

public sealed record GameCollisionDto(string ShipA, string ShipB, int[] Position, DateTimeOffset DetectedAt);

/// <summary>Creates configured game sessions with Ship aggregates, rule policies, collision checks, and JSON command factories.</summary>
public sealed class ConfiguredGameFactory
{
    private interface ICollisionCheckPolicy
    {
        void AfterCommand(Ship ship);
    }

    private sealed class NoopCollisionCheckPolicy : ICollisionCheckPolicy
    {
        public void AfterCommand(Ship ship) { }
    }

    private sealed class GridCollisionCheckPolicy(ISpatialGrid grid, ICollisionChecker checker) : ICollisionCheckPolicy
    {
        public void AfterCommand(Ship ship)
        {
            grid.Add(ship);
            Ioc.Resolve<ICommand>("Commands.CheckCollision", ship, grid, checker).Execute();
        }
    }

    private sealed record GameConfiguration(
        GameRulesSnapshotDto EffectiveRules,
        IReadOnlyDictionary<string, CommandDefinitionDto> DefinedCommands,
        IReadOnlyDictionary<string, CommandDefinitionDto> AllowedCommands,
        GameRulesSnapshotDto? SnapshotRules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? SnapshotCommands);

    private static readonly IReadOnlyDictionary<bool, Func<NVector, Angle, NVector>?> HeadingPolicies =
        new Dictionary<bool, Func<NVector, Angle, NVector>?>
        {
            [false] = null,
            [true] = ShipHeadingMath.AlongHeading
        };

    private static readonly IReadOnlyDictionary<bool, IFuelMovePolicy> FuelPolicies =
        new Dictionary<bool, IFuelMovePolicy>
        {
            [true] = new BurnFuelMovePolicy(),
            [false] = new FreeFuelMovePolicy()
        };

    private static readonly IReadOnlyDictionary<bool, Func<IEnumerable<Ship>, Func<string, object[], object>, ICollisionCheckPolicy>> CollisionPolicies =
        new Dictionary<bool, Func<IEnumerable<Ship>, Func<string, object[], object>, ICollisionCheckPolicy>>
        {
            [false] = (_, _) => new NoopCollisionCheckPolicy(),
            [true] = (ships, resolve) =>
            {
                var grid = (ISpatialGrid)resolve("Collision.Grid", [10]);
                var checker = (ICollisionChecker)resolve("Collision.Checker", [1.5]);
                foreach (var ship in ships) grid.Add(ship);
                return new GridCollisionCheckPolicy(grid, checker);
            }
        };

    private static readonly IReadOnlyDictionary<string, Func<Ship, string>> TelemetryFormatters =
        new Dictionary<string, Func<Ship, string>>(StringComparer.Ordinal)
        {
            ["Move"] = ship => $"position=[{FormatVector(ship.Position)}], fuel={ship.FuelLevel}",
            ["Rotate"] = ship => $"angle=[{ship.Angle.Degrees},{ship.Angle.Denominator}]"
        };

    public bool FollowHeading { get; init; }
    public GameRulesSnapshotDto? DefaultRules { get; init; }
    public IReadOnlyDictionary<string, CommandDefinitionDto>? DefaultCommands { get; init; }

    private readonly IGameScopeFactory _scopes;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IDictionary<string, object>>> _objects = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HashSet<string>> _objectIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameConfiguration> _gameConfigs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameCollisionDto?> _collisions = new(StringComparer.Ordinal);

    public ConfiguredGameFactory(IGameScopeFactory scopes, Action<string> log)
    {
        _scopes = scopes;
        _log = log;
    }

    public GameSession Create(GameOptions options) => Create(options, null, null);

    public GameSession Create(
        GameOptions options,
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands)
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
        Attach(options.Id, scope, objects, registerObjectLookup: true, rules, commands);
        return new GameSession(options.Id, scope);
    }

    // Restored sessions already have a scope and a Game.Object lookup.
    public void Attach(
        string gameId,
        object scope,
        IReadOnlyDictionary<string, IDictionary<string, object>> objects,
        bool registerObjectLookup = true,
        GameRulesSnapshotDto? rules = null,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands = null)
    {
        var snapshotRules = rules ?? DefaultRules ?? (FollowHeading ? new GameRulesSnapshotDto(BurnFuel: true, FollowHeading: true) : null);
        var snapshotCommands = commands ?? DefaultCommands;
        var effectiveRules = snapshotRules ?? new GameRulesSnapshotDto(BurnFuel: true, FollowHeading: FollowHeading);
        var definedCommands = snapshotCommands ?? GameRulePolicyCatalog.DefaultCommands();

        var validationErrors = new List<string>();
        GameRulePolicyCatalog.Validate(effectiveRules, definedCommands, validationErrors);
        if (validationErrors.Count > 0)
            throw new ArgumentException(string.Join(" ", validationErrors));

        var allowedCommands = GameRulePolicyCatalog.ResolveEffectiveCommands(effectiveRules, definedCommands);
        var motionPolicy = BuildMotionPolicy(effectiveRules);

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
            new RegisterIoCDependencyMacroCommand().Execute();
            new RegisterIoCDependencyCollision().Execute();
            new RegisterIoCDependencyShip
            {
                VelocityForHeading = HeadingPolicies[effectiveRules.FollowHeading],
                FuelPolicy = FuelPolicies[effectiveRules.BurnFuel],
                MotionPolicy = motionPolicy
            }.Execute();

            var collisionPolicy = CollisionPolicies[effectiveRules.CheckCollisions](
                objects.Values.Select(values => (Ship)values["Ship"]),
                (key, args) => Ioc.Resolve<object>(key, args));

            Ioc.Resolve<App.ICommand>("IoC.Register", "Collision.Policy",
                (Func<object[], object>)(_ => collisionPolicy)).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.CollisionHandler",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                {
                    var shipA = (Ship)args[0];
                    var shipB = (Ship)args[1];
                    var pos = Enumerable.Range(0, shipA.Position.Size).Select(i => shipA.Position[i]).ToArray();
                    var collision = new GameCollisionDto(
                        shipA.Id.ToString() ?? "shipA",
                        shipB.Id.ToString() ?? "shipB",
                        pos,
                        DateTimeOffset.UtcNow);
                    _collisions[gameId] = collision;
                    _log($"Collision detected: game={gameId}, shipA={collision.ShipA}, shipB={collision.ShipB}, position=[{FormatVector(shipA.Position)}]");
                }))).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "Ship.CheckCollisions",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                {
                    var ship = args[0] is Ship direct ? direct : (Ship)((IDictionary<string, object>)args[0])["Ship"];
                    collisionPolicy.AfterCommand(ship);
                }))).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Position"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Velocity"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                    ((IDictionary<string, object>)args[0])["Position"] = (NVector)args[1]))).Execute();

            foreach (var (commandName, definition) in allowedCommands)
            {
                var steps = definition.Steps.ToArray();
                Ioc.Resolve<App.ICommand>("IoC.Register", $"Specs.{commandName}",
                    (Func<object[], object>)(_ => steps)).Execute();
                Ioc.Resolve<App.ICommand>("IoC.Register", $"Commands.{commandName}",
                    (Func<object[], object>)(args => new CreateMacroCommandStrategy(commandName).Resolve(args))).Execute();
            }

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
        _gameConfigs[gameId] = new GameConfiguration(effectiveRules, definedCommands, allowedCommands, snapshotRules, snapshotCommands);
        _collisions[gameId] = null;
        Publish(gameId);
    }

    private static IMotionRulePolicy BuildMotionPolicy(GameRulesSnapshotDto rules)
    {
        var policies = new List<IMotionRulePolicy>();
        if (rules.MaxStep is { } maxStep)
            policies.Add(new MaxStepMotionPolicy(maxStep));
        if (rules.FieldBounds is { } bounds)
            policies.Add(new FieldBoundsMotionPolicy(bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY));

        return policies.Count == 0
            ? new UnboundedMotionPolicy()
            : new CompositeMotionPolicy(policies.ToArray());
    }

    internal void Detach(string id)
    {
        _collisions.TryRemove(id, out _);
        _gameConfigs.TryRemove(id, out _);
        _objectIds.TryRemove(id, out _);
        _objects.TryRemove(id, out _);
        _published.TryRemove(id, out _);
    }

    public GameRulesSnapshotDto ReadRules(string id) => _gameConfigs[id].EffectiveRules;

    public IReadOnlyDictionary<string, CommandDefinitionDto> ReadAllowedCommands(string id) => _gameConfigs[id].AllowedCommands;

    public GameCollisionDto? ReadCollision(string id) => _collisions.TryGetValue(id, out var collision) ? collision : null;

    public void ClearCollision(string id)
    {
        if (_collisions.ContainsKey(id))
            _collisions[id] = null;
    }

    public IReadOnlyCollection<string> ReadObjectIds(string id) =>
        _objectIds.TryGetValue(id, out var ids) ? ids.ToArray() : Array.Empty<string>();

    public void ValidateCommandArguments(string gameId, string commandName, JsonElement arguments)
    {
        if (!_gameConfigs.TryGetValue(gameId, out var config) ||
            !config.AllowedCommands.TryGetValue(commandName, out var definition) ||
            !_objectIds.TryGetValue(gameId, out var knownObjectIds))
        {
            throw new InvalidOperationException(SubmissionReasons.UnknownCommand);
        }

        CommandArgumentBinder.Bind(definition, arguments, knownObjectIds);
    }

    internal GameStateSnapshotDto CaptureDrained(string id)
    {
        var config = _gameConfigs[id];
        return new GameStateSnapshotDto(
            _objects[id].Values.Select(CaptureShip).ToArray(),
            [],
            config.SnapshotRules,
            config.SnapshotCommands);
    }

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
            var config = _gameConfigs[game.Id];
            builder.BeginGame(game.Id, game.Generation, routes[game.Id]);
            foreach (var (id, values) in _objects[game.Id])
                builder.AddObject(CaptureShip(values));
            builder.ConfigureGamePolicy(config.SnapshotRules, config.SnapshotCommands);
            builder.EndGame();
        }
        builder.EndServer();
        return builder.Build();
    }

    public IGameCommandFactory CreateCommandFactory() => new ConfiguredCommandFactory(PrepareConfiguredCommand);

    private static string FormatVector(NVector vector) =>
        string.Join(",", Enumerable.Range(0, vector.Size).Select(index => vector[index]));

    private static string FormatShipTelemetry(string commandName, Ship ship) =>
        TelemetryFormatters.TryGetValue(commandName, out var format)
            ? format(ship)
            : $"position=[{FormatVector(ship.Position)}], angle=[{ship.Angle.Degrees},{ship.Angle.Denominator}], fuel={ship.FuelLevel}";

    private ICommand PrepareConfiguredCommand(CommandRequestDto request)
    {
        if (!_gameConfigs.TryGetValue(request.GameId, out var config) ||
            !config.AllowedCommands.TryGetValue(request.Command, out var definition) ||
            !_objectIds.TryGetValue(request.GameId, out var knownObjectIds))
        {
            throw new InvalidOperationException(SubmissionReasons.UnknownCommand);
        }

        var (objectId, boundArgs) = CommandArgumentBinder.Bind(definition, request.Arguments, knownObjectIds);
        var commandName = request.Command;

        // Only immutable IDs and validated arguments cross the HTTP/worker boundary. IoC is resolved inside the game's scope.
        return new CallbackCommand(() =>
        {
            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", objectId);
            Ioc.Resolve<ICommand>($"Commands.{commandName}", obj, boundArgs).Execute();
            var ship = (Ship)obj["Ship"];
            Ioc.Resolve<ICollisionCheckPolicy>("Collision.Policy").AfterCommand(ship);
            _log($"Executed {commandName}: game={request.GameId}, object={objectId}, commandId={request.CommandId}, " +
                FormatShipTelemetry(commandName, ship));
        });
    }

    private sealed class ConfiguredCommandFactory(Func<CommandRequestDto, ICommand> prepare) : IGameCommandFactory
    {
        public ICommand Create(CommandRequestDto request) => prepare(request);
    }

    private sealed class CallbackCommand(Action action) : ICommand, App.ICommand
    {
        public void Execute() => action();
    }
}

using System.Collections.Concurrent;
using System.Text.Json;
using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Server;

public sealed record GameCollisionDto(string ShipA, string ShipB, int[] Position, DateTimeOffset DetectedAt);

public sealed record GameShotDto(
    string ShooterId,
    int[] From,
    int[] To,
    string? HitShipId,
    int Damage,
    int? RemainingHealth,
    DateTimeOffset FiredAt);

/// <summary>Creates configured game sessions with Ship aggregates, rule policies, collision checks, combat, and JSON command factories.</summary>
public sealed class ConfiguredGameFactory
{
    private sealed record UiShipSnapshotDto(
        string Id,
        int[] Position,
        int[] Velocity,
        int Direction,
        int AngularVelocity,
        int FuelLevel,
        int FuelConsumption,
        int AngleDenominator,
        int Health,
        int MaxHealth);

    private interface ICollisionCheckPolicy
    {
        void Check(Ship ship, NVector start);
        void Refresh(Ship ship);
    }

    private sealed class NoopCollisionCheckPolicy : ICollisionCheckPolicy
    {
        public void Check(Ship ship, NVector start) { }
        public void Refresh(Ship ship) { }
    }

    private static readonly CollisionMaskTable HullMasks = new(
        [new ShapeMask(Ship.HullShape, [(0, 0), (1, 0)])], angleSteps: 8, maxOffset: 2);

    private sealed class GridCollisionCheckPolicy(ISpatialGrid grid, ICollisionChecker checker) : ICollisionCheckPolicy
    {
        private sealed class Step(Ship ship, NVector start, NVector velocity) : IMovingObject, IShapedObject
        {
            public string Shape { get; } = ship.Shape;
            public Angle CollisionAngle { get; } = ship.Angle;
            public NVector Position { get; set; } = start;
            public NVector Velocity { get; } = velocity;
        }

        public void Refresh(Ship ship) => grid.Add(ship);

        public void Check(Ship ship, NVector start)
        {
            var end = ship.Position;
            var step = new Step(ship, start, new NVector(end[0] - start[0], end[1] - start[1]));
            Ioc.Resolve<ICommand>("Commands.CheckCollision", ship, grid, checker, step).Execute();
        }
    }

    private sealed class DelegatingFuelPolicy(Func<IFuelMovePolicy> current) : IFuelMovePolicy
    {
        public int NextFuelLevel(Ship ship) => current().NextFuelLevel(ship);
    }

    private sealed class DelegatingMotionPolicy(Func<IMotionRulePolicy> current) : IMotionRulePolicy
    {
        public void ValidateMove(NVector from, NVector velocity, NVector to) => current().ValidateMove(from, velocity, to);
    }

    private sealed class DelegatingCollisionPolicy(Func<ICollisionCheckPolicy> current) : ICollisionCheckPolicy
    {
        public void Check(Ship ship, NVector start) => current().Check(ship, start);
        public void Refresh(Ship ship) => current().Refresh(ship);
    }

    private sealed record GameConfiguration(
        GameRulesSnapshotDto EffectiveRules,
        IReadOnlyDictionary<string, CommandDefinitionDto> DefinedCommands,
        IReadOnlyDictionary<string, CommandDefinitionDto> AllowedCommands,
        GameRulesSnapshotDto? SnapshotRules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? SnapshotCommands,
        IFuelMovePolicy FuelPolicy,
        IMotionRulePolicy MotionPolicy,
        Func<Ship, Angle, NVector>? HeadingPolicy,
        ICollisionCheckPolicy CollisionPolicy);

    private static readonly IReadOnlyDictionary<bool, Func<Ship, Angle, NVector>?> HeadingPolicies =
        new Dictionary<bool, Func<Ship, Angle, NVector>?>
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

    private static readonly IReadOnlyDictionary<bool, Func<IEnumerable<Ship>, ISpatialGrid, ICollisionChecker, ICollisionCheckPolicy>> CollisionPolicies =
        new Dictionary<bool, Func<IEnumerable<Ship>, ISpatialGrid, ICollisionChecker, ICollisionCheckPolicy>>
        {
            [false] = (_, _, _) => new NoopCollisionCheckPolicy(),
            [true] = (ships, grid, checker) =>
            {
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
    public Action<string, GameOutcomeDto>? OnGameFinished { get; set; }

    private readonly IGameScopeFactory _scopes;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IDictionary<string, object>>> _objects = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameObjectSnapshotDto[]> _initialObjects = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HashSet<string>> _objectIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameConfiguration> _gameConfigs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ISpatialGrid> _grids = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ICollisionChecker> _checkers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameCollisionDto?> _collisions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameShotDto?> _lastShots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GameOutcomeDto?> _outcomes = new(StringComparer.Ordinal);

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
            var velocity = new NVector(item.Velocity);
            var direction = new Angle(item.Direction ?? [0, 360]);
            var maxHealth = item.MaxHealth ?? Ship.DefaultHealth;
            var health = item.Health ?? maxHealth;
            objects.Add(item.Id, new UObject(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["Position"] = new NVector(item.Position),
                ["Velocity"] = velocity,
                ["Speed"] = item.Speed ?? ShipHeadingMath.Magnitude(velocity),
                ["Angle"] = direction,
                ["AngleVelocity"] = new Angle(item.AngleVelocity ?? [0, direction.Denominator]),
                ["FuelLevel"] = item.FuelLevel ?? 0,
                ["FuelConsumption"] = item.FuelConsumption ?? 0,
                ["Health"] = health,
                ["MaxHealth"] = maxHealth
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
        Guard.Require(validationErrors.Count == 0, () => new ArgumentException(string.Join(" ", validationErrors)));

        var allowedCommands = GameRulePolicyCatalog.ResolveEffectiveCommands(effectiveRules, definedCommands);
        var motionPolicy = BuildMotionPolicy(effectiveRules);

        foreach (var (id, values) in objects)
        {
            var direction = (Angle)values["Angle"];
            var rotation = (Angle)values["AngleVelocity"];
            Guard.Require(direction.Denominator > 0 && direction.Denominator == rotation.Denominator,
                () => new ArgumentException("Direction and angular velocity need the same positive denominator."));
            var maxHealth = values.TryGetValue("MaxHealth", out var rawMax) ? (int)rawMax : Ship.DefaultHealth;
            var health = values.TryGetValue("Health", out var rawHealth) ? (int)rawHealth : maxHealth;
            values["Health"] = health;
            values["MaxHealth"] = maxHealth;
            values["Ship"] = new Ship(id, (NVector)values["Position"], (NVector)values["Velocity"],
                direction, (int)values["FuelLevel"], (int)values["FuelConsumption"], rotation, health, maxHealth,
                values.TryGetValue("Speed", out var speed) ? (double)speed : null);
        }

        ISpatialGrid grid = null!;
        ICollisionChecker checker = null!;

        _scopes.Execute(scope, new CallbackCommand(() =>
        {
            new RegisterAdapterCommand<IMovingObject>().Execute();
            new RegisterIoCDependencyTransaction().Execute();
            new RegisterIoCDependencyBurnFuelCommand().Execute();
            new RegisterIoCDependencyMacroCommand().Execute();
            new RegisterIoCDependencyCollision().Execute();
            new RegisterIoCDependencyShip
            {
                VelocityForHeading = (ship, angle) => _gameConfigs[gameId].HeadingPolicy?.Invoke(ship, angle) ?? ship.Velocity,
                FuelPolicy = new DelegatingFuelPolicy(() => _gameConfigs[gameId].FuelPolicy),
                MotionPolicy = new DelegatingMotionPolicy(() => _gameConfigs[gameId].MotionPolicy)
            }.Execute();

            grid = Ioc.Resolve<ISpatialGrid>("Collision.Grid", 10);
            checker = Ioc.Resolve<ICollisionChecker>("Collision.DiscreteChecker", HullMasks);
            var collisionPolicy = new DelegatingCollisionPolicy(() => _gameConfigs[gameId].CollisionPolicy);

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

                    var damage = _gameConfigs[gameId].EffectiveRules.CollisionDamage ?? 0;
                    Guard.When(damage > 0, () => ApplyCollisionDamage(gameId, objects, collision, shipA, shipB, damage));
                }))).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.ShotHandler",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                {
                    var shooter = (Ship)args[0];
                    var from = (int[])args[1];
                    var to = (int[])args[2];
                    var hitTarget = args[3] as Ship;
                    var damage = (int)args[4];
                    var hitId = hitTarget?.Id.ToString();
                    int? remaining = hitTarget?.Health;
                    _lastShots[gameId] = new GameShotDto(
                        shooter.Id.ToString() ?? "ship",
                        from,
                        to,
                        hitId,
                        damage,
                        remaining,
                        DateTimeOffset.UtcNow);
                    Guard.When(hitTarget is not null, () =>
                    {
                        Publish(gameId);
                        _log($"Hit: game={gameId}, shooter={shooter.Id}, target={hitId}, damage={damage}, health={remaining}");
                        Guard.When(hitTarget!.Health <= 0, () =>
                        {
                            var outcome = BuildBattleOutcome(shooter.Id.ToString()!, hitId!);
                            _outcomes[gameId] = outcome;
                            OnGameFinished?.Invoke(gameId, outcome);
                        });
                    });
                }))).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "Ship.MoveAndCheck",
                (Func<object[], object>)(args =>
                {
                    var move = Ioc.Resolve<ICommand>("Ship.Move", args);
                    var ship = args[0] is Ship direct ? direct : (Ship)((IDictionary<string, object>)args[0])["Ship"];
                    return new CallbackCommand(() =>
                    {
                        var start = ship.Position;
                        move.Execute();
                        collisionPolicy.Check(ship, start);
                    });
                })).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "Ship.CheckCollisions",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                {
                    var ship = args[0] is Ship direct ? direct : (Ship)((IDictionary<string, object>)args[0])["Ship"];
                    collisionPolicy.Check(ship, ship.Position);
                }))).Execute();

            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Position"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Velocity"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                    ((IDictionary<string, object>)args[0])["Position"] = (NVector)args[1]))).Execute();

            foreach (var (commandName, definition) in definedCommands)
            {
                // An explicit check immediately after Move is already covered by its decorator.
                var steps = definition.Steps
                    .Where((step, i) => step != "Ship.CheckCollisions" || i == 0 || definition.Steps[i - 1] != "Ship.Move")
                    .Select(step => step == "Ship.Move" ? "Ship.MoveAndCheck" : step)
                    .ToArray();
                Ioc.Resolve<App.ICommand>("IoC.Register", $"Specs.{commandName}",
                    (Func<object[], object>)(_ => steps)).Execute();
                Ioc.Resolve<App.ICommand>("IoC.Register", $"Commands.{commandName}",
                    (Func<object[], object>)(args => new CreateMacroCommandStrategy(commandName).Resolve(args))).Execute();
            }

            Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.MoveCommand",
                (Func<object[], object>)(args => Ioc.Resolve<ICommand>("Ship.Move", args[0]))).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.RotateCommand",
                (Func<object[], object>)(args => Ioc.Resolve<ICommand>("Ship.Rotate", args[0]))).Execute();

            Guard.When(registerObjectLookup, () =>
                Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Object",
                    (Func<object[], object>)(args => objects[(string)args[0]])).Execute());
            Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Objects",
                (Func<object[], object>)(_ => objects)).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Ship",
                (Func<object[], object>)(args => objects[(string)args[0]]["Ship"])).Execute();
        }));

        var ships = objects.Values.Select(values => (Ship)values["Ship"]).ToArray();
        var initialCollisionPolicy = CollisionPolicies[effectiveRules.CheckCollisions](ships, grid, checker);
        var config = new GameConfiguration(
            effectiveRules,
            definedCommands,
            allowedCommands,
            snapshotRules,
            snapshotCommands,
            FuelPolicies[effectiveRules.BurnFuel],
            motionPolicy,
            HeadingPolicies[effectiveRules.FollowHeading],
            initialCollisionPolicy);

        Guard.Require(_objects.TryAdd(gameId, objects), () => new InvalidOperationException("Duplicate game."));
        _initialObjects[gameId] = objects.Select(pair => CaptureShip(pair.Value) with
        {
            Health = ((Ship)pair.Value["Ship"]).Health,
            MaxHealth = ((Ship)pair.Value["Ship"]).MaxHealth
        }).ToArray();
        _objectIds[gameId] = objects.Keys.ToHashSet(StringComparer.Ordinal);
        _grids[gameId] = grid;
        _checkers[gameId] = checker;
        _gameConfigs[gameId] = config;
        _collisions[gameId] = null;
        _lastShots[gameId] = null;
        _outcomes[gameId] = null;
        Publish(gameId);
    }

    private void ApplyCollisionDamage(
        string gameId,
        IReadOnlyDictionary<string, IDictionary<string, object>> objects,
        GameCollisionDto collision,
        Ship shipA,
        Ship shipB,
        int damage)
    {
        shipA.Health = Math.Max(0, shipA.Health - damage);
        shipB.Health = Math.Max(0, shipB.Health - damage);
        Guard.When(objects.ContainsKey(collision.ShipA), () => objects[collision.ShipA]["Health"] = shipA.Health);
        Guard.When(objects.ContainsKey(collision.ShipB), () => objects[collision.ShipB]["Health"] = shipB.Health);

        Publish(gameId);
        _log($"Collision damage applied: game={gameId}, damage={damage}, {collision.ShipA}={shipA.Health}, {collision.ShipB}={shipB.Health}");
        Guard.When(shipA.Health <= 0 || shipB.Health <= 0, () =>
        {
            var outcome = BuildCollisionOutcome(shipA, shipB);
            _outcomes[gameId] = outcome;
            OnGameFinished?.Invoke(gameId, outcome);
        });
    }

    internal void ValidateStartRules(string gameId, GameRulesSnapshotDto rules)
    {
        var errors = new List<string>();
        GameRulePolicyCatalog.Validate(rules, _gameConfigs[gameId].DefinedCommands, errors);
        Guard.Require(errors.Count == 0, () => new ArgumentException(string.Join(" ", errors)));
        Guard.Reject(rules.CheckCollisions && _initialObjects[gameId].Any(ship => ship.Position.Length < 2),
            () => new ArgumentException("Collision checks require two-dimensional positions."));
    }

    public void ConfigureAndResetBeforeStart(string gameId, GameRulesSnapshotDto? customRules)
    {
        var existing = _gameConfigs.GetValueOrDefault(gameId);
        var objects = _objects.GetValueOrDefault(gameId);
        var initial = _initialObjects.GetValueOrDefault(gameId);
        Guard.Require(existing is not null && objects is not null && initial is not null, () => new KeyNotFoundException(gameId));

        var nextRules = customRules ?? ReadDefaultRules();
        ValidateStartRules(gameId, nextRules);
        var allowed = GameRulePolicyCatalog.ResolveEffectiveCommands(nextRules, existing!.DefinedCommands);
        var grid = _grids[gameId];
        var checker = _checkers[gameId];
        var resetShips = new List<Ship>();

        foreach (var snapshot in initial!)
        {
            var dict = objects![snapshot.Id];
            grid.Remove((Ship)dict["Ship"]);
            var pos = new NVector(snapshot.Position);
            var vel = new NVector(snapshot.Velocity);
            var dir = new Angle([snapshot.Direction, snapshot.AngleDenominator]);
            var rot = new Angle([snapshot.AngularVelocity, snapshot.AngleDenominator]);
            var maxHealth = snapshot.MaxHealth ?? Ship.DefaultHealth;
            var health = snapshot.Health ?? maxHealth;

            dict["Position"] = pos;
            dict["Velocity"] = vel;
            dict["Angle"] = dir;
            dict["AngleVelocity"] = rot;
            dict["FuelLevel"] = snapshot.FuelLevel;
            dict["FuelConsumption"] = snapshot.FuelConsumption;
            dict["Health"] = health;
            dict["MaxHealth"] = maxHealth;

            var ship = new Ship(snapshot.Id, pos, vel, dir, snapshot.FuelLevel, snapshot.FuelConsumption, rot, health, maxHealth, snapshot.Speed);
            dict["Speed"] = ship.Speed;
            dict["Ship"] = ship;
            resetShips.Add(ship);
        }

        var collisionPolicy = CollisionPolicies[nextRules.CheckCollisions](resetShips, grid, checker);
        _gameConfigs[gameId] = new GameConfiguration(
            nextRules,
            existing.DefinedCommands,
            allowed,
            nextRules,
            existing.DefinedCommands,
            FuelPolicies[nextRules.BurnFuel],
            BuildMotionPolicy(nextRules),
            HeadingPolicies[nextRules.FollowHeading],
            collisionPolicy);

        _collisions[gameId] = null;
        _lastShots[gameId] = null;
        _outcomes[gameId] = null;
        Publish(gameId);
    }

    private static GameOutcomeDto BuildBattleOutcome(string winnerId, string loserId) =>
        loserId == "ship-1"
            ? new("lost", winnerId, loserId, "Ваш корабль уничтожен", DateTimeOffset.UtcNow)
            : new("won", winnerId, loserId, $"Корабль {loserId} уничтожен", DateTimeOffset.UtcNow);

    private static GameOutcomeDto BuildCollisionOutcome(Ship shipA, Ship shipB)
    {
        var aId = shipA.Id.ToString() ?? "ship-1";
        var bId = shipB.Id.ToString() ?? "ship-2";
        var ship1 = aId == "ship-1" ? shipA : (bId == "ship-1" ? shipB : shipA);
        var other = ReferenceEquals(ship1, shipA) ? shipB : shipA;
        return ship1.Health <= 0
            ? new("lost", other.Id.ToString(), "ship-1", "Корабль уничтожен при столкновении", DateTimeOffset.UtcNow)
            : new("won", "ship-1", other.Id.ToString(), $"Корабль {other.Id} уничтожен при столкновении", DateTimeOffset.UtcNow);
    }

    public DslValidationResultDto ValidateRulesDsl(string gameId, string? dsl) =>
        GameRulesDsl.ParseAndValidate(dsl, _gameConfigs[gameId].DefinedCommands);

    private static IMotionRulePolicy BuildMotionPolicy(GameRulesSnapshotDto rules)
    {
        IMotionRulePolicy[] policies =
        [
            .. rules.MaxStep is { } maxStep ? new IMotionRulePolicy[] { new MaxStepMotionPolicy(maxStep) } : [],
            .. rules.FieldBounds is { } bounds ? new IMotionRulePolicy[] { new FieldBoundsMotionPolicy(bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY) } : []
        ];
        return policies.Length == 0 ? new UnboundedMotionPolicy() : new CompositeMotionPolicy(policies);
    }

    internal void Detach(string id)
    {
        _outcomes.TryRemove(id, out _);
        _lastShots.TryRemove(id, out _);
        _collisions.TryRemove(id, out _);
        _grids.TryRemove(id, out _);
        _checkers.TryRemove(id, out _);
        _initialObjects.TryRemove(id, out _);
        _gameConfigs.TryRemove(id, out _);
        _objectIds.TryRemove(id, out _);
        _objects.TryRemove(id, out _);
        _published.TryRemove(id, out _);
    }

    public GameRulesSnapshotDto ReadDefaultRules() =>
        DefaultRules ?? new GameRulesSnapshotDto(BurnFuel: true, FollowHeading: FollowHeading);

    public GameRulesSnapshotDto ReadRules(string id) => _gameConfigs[id].EffectiveRules;

    public IReadOnlyDictionary<string, CommandDefinitionDto> ReadAllowedCommands(string id) => _gameConfigs[id].AllowedCommands;

    public IReadOnlyDictionary<string, CommandDefinitionDto> ReadDefinedCommands(string id) => _gameConfigs[id].DefinedCommands;

    public GameCollisionDto? ReadCollision(string id) => _collisions.TryGetValue(id, out var collision) ? collision : null;

    public GameShotDto? ReadLastShot(string id) => _lastShots.TryGetValue(id, out var shot) ? shot : null;

    public GameOutcomeDto? ReadOutcome(string id) => _outcomes.TryGetValue(id, out var outcome) ? outcome : null;

    public void SetExitedOutcome(string id) =>
        Guard.When(_gameConfigs.ContainsKey(id), () =>
            _outcomes[id] = new("exited", null, null, "Игрок вышел из игры", DateTimeOffset.UtcNow));

    public void ClearCollision(string id) =>
        Guard.When(_collisions.ContainsKey(id), () => _collisions[id] = null);

    public IReadOnlyCollection<string> ReadObjectIds(string id) =>
        _objectIds.TryGetValue(id, out var ids) ? ids.ToArray() : Array.Empty<string>();

    public void ValidateCommandArguments(string gameId, string commandName, JsonElement arguments)
    {
        var config = _gameConfigs.GetValueOrDefault(gameId);
        var definition = config?.AllowedCommands.GetValueOrDefault(commandName);
        var knownObjectIds = _objectIds.GetValueOrDefault(gameId);
        Guard.Require(config is not null && definition is not null && knownObjectIds is not null,
            () => new InvalidOperationException(SubmissionReasons.UnknownCommand));

        CommandArgumentBinder.Bind(definition!, arguments, knownObjectIds!);
    }

    private static GameObjectSnapshotDto CopySnapshot(GameObjectSnapshotDto ship) =>
        ship with { Position = [.. ship.Position], Velocity = [.. ship.Velocity] };

    internal GameObjectSnapshotDto[] CaptureInitialObjects(string id) =>
        _initialObjects[id].Select(CopySnapshot).ToArray();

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
        var ships = _objects[id].Select(pair => CaptureUiShip(pair.Value)).ToArray();
        _published[id] = JsonSerializer.SerializeToElement(ships, JsonOptions);
    }

    private static UiShipSnapshotDto CaptureUiShip(IDictionary<string, object> values)
    {
        var ship = (Ship)values["Ship"];
        var snapshot = ship.CreateSnapshot();
        var velocity = snapshot.AngleVelocity!;
        Guard.Require(snapshot.Direction[1] == velocity[1], () => new InvalidOperationException("Incompatible angle units."));
        return new(snapshot.ShipId, snapshot.Position, snapshot.Velocity, snapshot.Direction[0], velocity[0],
            snapshot.FuelLevel, snapshot.FuelConsumption, snapshot.Direction[1], ship.Health, ship.MaxHealth);
    }

    private static GameObjectSnapshotDto CaptureShip(IDictionary<string, object> values)
    {
        var shipObj = (Ship)values["Ship"];
        var ship = shipObj.CreateSnapshot();
        var velocity = ship.AngleVelocity!;
        Guard.Require(ship.Direction[1] == velocity[1], () => new InvalidOperationException("Incompatible angle units."));
        var hasCustomHealth = shipObj.Health != Ship.DefaultHealth || shipObj.MaxHealth != Ship.DefaultHealth;
        return new(ship.ShipId, ship.Position, ship.Velocity, ship.Direction[0], velocity[0],
            ship.FuelLevel, ship.FuelConsumption, ship.Direction[1],
            hasCustomHealth ? shipObj.Health : null,
            hasCustomHealth ? shipObj.MaxHealth : null, ship.Speed);
    }

    public JsonElement ReadShips(string id) => _published[id];

    internal void RestoreSession(string id, GameSessionSnapshotDto session)
    {
        _initialObjects[id] = session.InitialObjects.Select(CopySnapshot).ToArray();
        _outcomes[id] = session.Outcome;
    }

    public ServerSnapshotDto CaptureStopped(IReadOnlyList<GameOptions> games,
        IReadOnlyDictionary<string, string> routes, long generation, GameModeRegistry? modes = null)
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
            var outcome = ReadOutcome(game.Id);
            var mode = modes?.ReadMode(game.Id);
            var savedMode = outcome is null
                ? new GameModeSnapshotDto(mode?.Name ?? "realtime", mode?.Opponent ?? "manual")
                : new GameModeSnapshotDto("finished", "manual");
            builder.ConfigureSession(new(savedMode, outcome, _initialObjects[game.Id]));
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
            : $"position=[{FormatVector(ship.Position)}], angle=[{ship.Angle.Degrees},{ship.Angle.Denominator}], fuel={ship.FuelLevel}, health={ship.Health}";

    private ICommand PrepareConfiguredCommand(CommandRequestDto request)
    {
        var config = _gameConfigs.GetValueOrDefault(request.GameId);
        var definition = config?.AllowedCommands.GetValueOrDefault(request.Command);
        var knownObjectIds = _objectIds.GetValueOrDefault(request.GameId);
        Guard.Require(config is not null && definition is not null && knownObjectIds is not null,
            () => new InvalidOperationException(SubmissionReasons.UnknownCommand));

        Guard.Reject(_outcomes.GetValueOrDefault(request.GameId) is not null,
            () => new InvalidOperationException("Игра завершена. Начните новую игру."));

        var (objectId, boundArgs) = CommandArgumentBinder.Bind(definition!, request.Arguments, knownObjectIds!);
        var commandName = request.Command;

        // Only immutable IDs and validated arguments cross the HTTP/worker boundary. IoC is resolved inside the game's scope.
        return new CallbackCommand(() =>
        {
            var current = _gameConfigs.GetValueOrDefault(request.GameId);
            Guard.Require(ReferenceEquals(current, config), () => new InvalidOperationException(SubmissionReasons.StaleGeneration));
            Guard.Reject(_outcomes.GetValueOrDefault(request.GameId) is not null,
                () => new InvalidOperationException("Игра завершена."));

            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", objectId);
            var ship = (Ship)obj["Ship"];
            Guard.Require(ship.Health > 0, () => new CommandException($"Корабль {objectId} уничтожен."));

            var policy = Ioc.Resolve<ICollisionCheckPolicy>("Collision.Policy");
            try { Ioc.Resolve<ICommand>($"Commands.{commandName}", obj, boundArgs).Execute(); }
            finally
            {
                // A failed macro can still have committed earlier moves or velocity changes.
                policy.Refresh(ship);
            }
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

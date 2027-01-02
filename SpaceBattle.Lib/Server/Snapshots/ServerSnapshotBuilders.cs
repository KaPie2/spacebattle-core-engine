using System.Text.Json;
using App;

namespace SpaceBattle.Lib.Server;

public static class ServerSnapshotReader
{
    public const int SupportedFormatVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Read(string json, IServerSnapshotBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var snapshot = new JsonServerSnapshotSerializer().Deserialize(json);
        Read(snapshot, builder);
    }

    public static void Read(ServerSnapshotDto snapshot, IServerSnapshotBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(builder);

        builder.BeginServer(snapshot.FormatVersion, snapshot.Generation);
        var routes = snapshot.Routes ?? new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var game in snapshot.Games ?? Array.Empty<GameSnapshotDto>())
        {
            Guard.Require(game is not null, () => new ArgumentException("Снимок игры не может быть null.", nameof(snapshot)));

            var workerId = routes.TryGetValue(game!.GameId ?? string.Empty, out var routeWorker)
                ? routeWorker
                : string.Empty;

            builder.BeginGame(game.GameId ?? string.Empty, game.Generation, workerId);

            Guard.Require(game.State.ValueKind == JsonValueKind.Object,
                () => new ArgumentException($"Состояние игры '{game.GameId}' должно быть JSON-объектом.", nameof(snapshot)));

            var state = game.State.Deserialize<GameStateSnapshotDto>(JsonOptions)
                ?? throw new ArgumentException($"Не удалось прочитать состояние игры '{game.GameId}'.", nameof(snapshot));

            foreach (var obj in state.Objects ?? Array.Empty<GameObjectSnapshotDto>())
            {
                Guard.Require(obj is not null, () => new ArgumentException($"Игровой объект в '{game.GameId}' не может быть null.", nameof(snapshot)));
                builder.AddObject(obj! with { Id = obj.Id ?? "", Position = obj.Position ?? [], Velocity = obj.Velocity ?? [] });
            }

            foreach (var pending in state.PendingCommands ?? Array.Empty<CommandRequestDto>())
            {
                Guard.Require(pending is not null, () => new ArgumentException($"Отложенная команда в '{game.GameId}' не может быть null.", nameof(snapshot)));
                builder.AddPendingCommand(pending!);
            }

            Guard.When(builder is IServerGamePolicyBuilder,
                () => ((IServerGamePolicyBuilder)builder).ConfigureGamePolicy(state.Rules, state.Commands));

            Guard.When(game.Session is not null && builder is IGameSessionSnapshotBuilder,
                () => ((IGameSessionSnapshotBuilder)builder).ConfigureSession(game.Session!));
            builder.EndGame();
        }

        builder.EndServer();
    }
}

public sealed class MacroSnapshotBuilder(params IServerSnapshotBuilder[] builders) : IGameSessionSnapshotBuilder
{
    private readonly IServerSnapshotBuilder[] _builders = builders ?? throw new ArgumentNullException(nameof(builders));

    public void BeginServer(int formatVersion, long generation)
    {
        foreach (var builder in _builders) builder.BeginServer(formatVersion, generation);
    }

    public void BeginGame(string gameId, long generation, string workerId)
    {
        foreach (var builder in _builders) builder.BeginGame(gameId, generation, workerId);
    }

    public void AddObject(GameObjectSnapshotDto item)
    {
        foreach (var builder in _builders) builder.AddObject(item);
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        foreach (var builder in _builders) builder.AddPendingCommand(command);
    }

    public void ConfigureGamePolicy(
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands)
    {
        foreach (var policyBuilder in _builders.OfType<IServerGamePolicyBuilder>())
            policyBuilder.ConfigureGamePolicy(rules, commands);
    }

    public void ConfigureSession(GameSessionSnapshotDto session)
    {
        foreach (var builder in _builders.OfType<IGameSessionSnapshotBuilder>())
            builder.ConfigureSession(session);
    }

    public void EndGame()
    {
        foreach (var builder in _builders) builder.EndGame();
    }

    public void EndServer()
    {
        foreach (var builder in _builders) builder.EndServer();
    }
}

public sealed class ServerSnapshotValidatorBuilder : IGameSessionSnapshotBuilder
{
    private readonly CommandRequestValidator _commandValidator = new();
    private readonly List<string> _errors = new();
    private readonly HashSet<string> _gameIds = new(StringComparer.Ordinal);
    private HashSet<string> _objectIds = new(StringComparer.Ordinal);
    private readonly List<CommandRequestDto> _pendingCommands = new();
    private GameRulesSnapshotDto? _currentRules;
    private IReadOnlyDictionary<string, CommandDefinitionDto>? _currentCommands;
    private string? _currentGameId;
    private long _currentGameGeneration;
    private bool _serverStarted;
    private bool _serverEnded;

    public IReadOnlyList<string> Errors => _errors;
    public bool IsValid => _serverStarted && _serverEnded && _errors.Count == 0;

    public void BeginServer(int formatVersion, long generation)
    {
        _errors.Clear();
        _gameIds.Clear();
        _currentGameId = null;
        _serverStarted = true;
        _serverEnded = false;

        Guard.When(formatVersion != ServerSnapshotReader.SupportedFormatVersion,
            () => _errors.Add($"Unsupported FormatVersion: {formatVersion}."));
        Guard.When(generation < 0, () => _errors.Add("Server Generation must be non-negative."));
    }

    public void BeginGame(string gameId, long generation, string workerId)
    {
        EnsureServerOpen();
        Guard.When(_currentGameId is not null, () => _errors.Add($"Previous game '{_currentGameId}' was not closed."));

        _currentGameId = gameId;
        _currentGameGeneration = generation;
        _objectIds = new HashSet<string>(StringComparer.Ordinal);
        _pendingCommands.Clear();
        _currentRules = null;
        _currentCommands = null;

        var blankGameId = string.IsNullOrWhiteSpace(gameId);
        Guard.When(blankGameId, () => _errors.Add("GameId is required."));
        Guard.When(!blankGameId && !_gameIds.Add(gameId), () => _errors.Add($"Duplicate GameId '{gameId}'."));

        Guard.When(generation < 0, () => _errors.Add($"Game '{gameId}' Generation must be non-negative."));
        Guard.When(string.IsNullOrWhiteSpace(workerId), () => _errors.Add($"Game '{gameId}' route workerId is required."));
    }

    public void AddObject(GameObjectSnapshotDto item)
    {
        EnsureGameOpen();
        ValidateObject(item, _objectIds);
    }

    private void ValidateObject(GameObjectSnapshotDto item, HashSet<string> ids)
    {
        var objectId = item.Id;
        var position = item.Position;
        var velocity = item.Velocity;
        Guard.When(item.AngleDenominator <= 0, () => _errors.Add($"Object '{objectId}' has an invalid angle denominator."));
        Guard.When(item.Speed is { } speed && (!double.IsFinite(speed) || speed < 0),
            () => _errors.Add($"Object '{objectId}' has invalid speed."));
        Guard.When(item.FuelLevel < 0 || item.FuelConsumption < 0, () => _errors.Add($"Object '{objectId}' has invalid fuel."));
        Guard.When(item.MaxHealth is <= 0 || item.Health is < 0 ||
            (item.Health is { } h && h > (item.MaxHealth ?? Ship.DefaultHealth)),
            () => _errors.Add($"Object '{objectId}' has invalid health."));

        var blankId = string.IsNullOrWhiteSpace(objectId);
        Guard.When(blankId, () => _errors.Add($"Object Id in game '{_currentGameId}' is required."));
        Guard.When(!blankId && !ids.Add(objectId), () => _errors.Add($"Duplicate Object Id '{objectId}' in game '{_currentGameId}'."));

        Guard.When(position is null || velocity is null || position.Length == 0 || position.Length != velocity.Length,
            () => _errors.Add($"Object '{objectId}' in game '{_currentGameId}' has invalid Position/Velocity dimensions."));
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        EnsureGameOpen();
        Guard.When(command is null, () => _errors.Add($"Pending command in game '{_currentGameId}' is null."));
        Guard.When(command is not null, () =>
        {
            var error = _commandValidator.Validate(command!);
            Guard.When(error is not null, () => _errors.Add($"Pending command in game '{_currentGameId}': {error}"));
            Guard.When(!string.Equals(command!.GameId, _currentGameId, StringComparison.Ordinal),
                () => _errors.Add($"Pending command GameId '{command.GameId}' does not match '{_currentGameId}'."));
            Guard.When(command.Generation > _currentGameGeneration,
                () => _errors.Add($"Pending command Generation {command.Generation} exceeds game generation {_currentGameGeneration}."));

            _pendingCommands.Add(command);
        });
    }

    public void ConfigureGamePolicy(
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands)
    {
        EnsureGameOpen();
        _currentRules = rules;
        _currentCommands = commands;
        GameRulePolicyCatalog.Validate(rules, commands, _errors);
    }

    public void ConfigureSession(GameSessionSnapshotDto session)
    {
        EnsureGameOpen();
        var missingInitial = session.InitialObjects is null || session.InitialObjects.Any(item => item is null);
        Guard.When(missingInitial, () => _errors.Add("Missing initial game objects."));
        Guard.When(!missingInitial, () => ValidatePopulatedSession(session));
    }

    private void ValidatePopulatedSession(GameSessionSnapshotDto session)
    {
        var initial = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in session.InitialObjects!) ValidateObject(item, initial);
        Guard.When(!initial.SetEquals(_objectIds), () => _errors.Add("Initial and current ship IDs differ."));

        var validMode = session.Mode is { Name: "realtime" or "programmed" or "finished", Opponent: "manual" or "bot" };
        Guard.When(!validMode, () => _errors.Add("Invalid saved game mode."));
        Guard.When(validMode, () => ValidateSessionPhase(session));
    }

    private void ValidateSessionPhase(GameSessionSnapshotDto session)
    {
        var isFinished = session.Mode.Name == "finished";
        Guard.When(!isFinished && session.Outcome is not null, () => _errors.Add("An active game cannot have an outcome."));
        Guard.When(isFinished, () =>
        {
            Guard.When(_pendingCommands.Count != 0, () => _errors.Add("A finished game cannot have pending commands."));
            var result = session.Outcome;
            Guard.When(result is null || result.FinishedAt == default || string.IsNullOrWhiteSpace(result.Reason) ||
                !ValidParticipants(result), () => _errors.Add("Invalid finished game outcome."));
        });
    }

    private bool ValidParticipants(GameOutcomeDto result) => result.Status switch
    {
        "exited" => result.WinnerId is null && result.LoserId is null,
        "won" or "lost" => result.WinnerId != result.LoserId &&
            result.WinnerId is not null && _objectIds.Contains(result.WinnerId) &&
            result.LoserId is not null && _objectIds.Contains(result.LoserId),
        _ => false
    };

    public void EndGame()
    {
        EnsureGameOpen();
        Guard.When(_currentCommands is not null, ValidatePendingCommands);
        _currentGameId = null;
    }

    private void ValidatePendingCommands()
    {
        IReadOnlyDictionary<string, CommandDefinitionDto> effectiveCommands;
        try
        {
            effectiveCommands = _currentRules is null
                ? _currentCommands!
                : GameRulePolicyCatalog.ResolveEffectiveCommands(_currentRules, _currentCommands!);
        }
        catch (ArgumentException error)
        {
            _errors.Add(error.Message);
            effectiveCommands = new Dictionary<string, CommandDefinitionDto>(StringComparer.Ordinal);
        }

        foreach (var pending in _pendingCommands)
        {
            var allowed = effectiveCommands.TryGetValue(pending.Command, out var def);
            Guard.When(!allowed, () =>
                _errors.Add($"Pending command '{pending.Command}' is not allowed in game '{_currentGameId}'."));
            Guard.When(allowed, () => ValidatePendingArguments(pending, def!));
        }
    }

    private void ValidatePendingArguments(CommandRequestDto pending, CommandDefinitionDto def)
    {
        try
        {
            CommandArgumentBinder.Bind(def, pending.Arguments, _objectIds);
        }
        catch (InvalidOperationException)
        {
            _errors.Add($"Pending command '{pending.Command}' in game '{_currentGameId}' has invalid arguments.");
        }
    }

    public void EndServer()
    {
        EnsureServerOpen();
        Guard.When(_currentGameId is not null, () => _errors.Add($"Game '{_currentGameId}' was not closed before EndServer."));
        Guard.When(_gameIds.Count == 0, () => _errors.Add("Snapshot must contain at least one game."));
        _serverEnded = true;
    }

    private void EnsureServerOpen() =>
        Guard.When(!_serverStarted || _serverEnded, () => _errors.Add("Server block is not active."));

    private void EnsureGameOpen()
    {
        EnsureServerOpen();
        Guard.When(_currentGameId is null, () => _errors.Add("Game block is not active."));
    }
}

public sealed class ServerSnapshotDocumentBuilder : IGameSessionSnapshotBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private int _formatVersion;
    private long _generation;
    private readonly List<GameSnapshotDto> _games = new();
    private readonly Dictionary<string, string> _routes = new(StringComparer.Ordinal);
    private string? _currentGameId;
    private long _currentGameGeneration;
    private GameSessionSnapshotDto? _session;
    private List<GameObjectSnapshotDto>? _currentObjects;
    private List<CommandRequestDto>? _currentPending;
    private GameRulesSnapshotDto? _currentRules;
    private IReadOnlyDictionary<string, CommandDefinitionDto>? _currentCommands;
    private bool _completed;

    public void BeginServer(int formatVersion, long generation)
    {
        _formatVersion = formatVersion;
        _generation = generation;
        _games.Clear();
        _routes.Clear();
        _currentGameId = null;
        _currentRules = null;
        _currentCommands = null;
        _completed = false;
    }

    public void BeginGame(string gameId, long generation, string workerId)
    {
        Guard.Reject(string.IsNullOrWhiteSpace(gameId), () => new ArgumentException("GameId is required.", nameof(gameId)));

        _currentGameId = gameId;
        _currentGameGeneration = generation;
        _session = null;
        _currentObjects = new List<GameObjectSnapshotDto>();
        _currentPending = new List<CommandRequestDto>();
        _currentRules = null;
        _currentCommands = null;
        _routes[gameId] = workerId;
    }

    public void AddObject(GameObjectSnapshotDto item)
    {
        ArgumentNullException.ThrowIfNull(item.Position);
        ArgumentNullException.ThrowIfNull(item.Velocity);
        Guard.Require(_currentObjects is not null, () => new InvalidOperationException("Call BeginGame before AddObject."));

        _currentObjects!.Add(item with { Position = [.. item.Position], Velocity = [.. item.Velocity] });
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        ArgumentNullException.ThrowIfNull(command);
        Guard.Require(_currentPending is not null, () => new InvalidOperationException("Call BeginGame before AddPendingCommand."));

        _currentPending!.Add(command);
    }

    public void ConfigureGamePolicy(
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands)
    {
        Guard.Require(_currentGameId is not null, () => new InvalidOperationException("Call BeginGame before ConfigureGamePolicy."));

        _currentRules = rules;
        _currentCommands = commands;
    }

    public void ConfigureSession(GameSessionSnapshotDto session)
    {
        Guard.Require(_currentGameId is not null, () => new InvalidOperationException("No active game."));
        _session = session;
    }

    public void EndGame()
    {
        Guard.Require(_currentGameId is not null && _currentObjects is not null && _currentPending is not null,
            () => new InvalidOperationException("No active game to close."));

        var state = new GameStateSnapshotDto(_currentObjects!, _currentPending!, _currentRules, _currentCommands);
        var stateJson = JsonSerializer.SerializeToElement(state, JsonOptions);
        _games.Add(new GameSnapshotDto(_currentGameId!, _currentGameGeneration, stateJson) { Session = _session });
        _currentGameId = null;
        _currentObjects = null;
        _currentPending = null;
        _currentRules = null;
        _currentCommands = null;
    }

    public void EndServer()
    {
        Guard.Reject(_currentGameId is not null, () => new InvalidOperationException("Close the active game before EndServer."));

        _completed = true;
    }

    public ServerSnapshotDto Build()
    {
        Guard.Require(_completed, () => new InvalidOperationException("Snapshot build is not completed."));

        return new ServerSnapshotDto(_formatVersion, _generation, _games.ToArray(), new Dictionary<string, string>(_routes, StringComparer.Ordinal));
    }

    public string ToJson() => new JsonServerSnapshotSerializer().Serialize(Build());
}

public sealed class RestoredServerBuilder : IGameSessionSnapshotBuilder
{
    private readonly Action<string, object, IReadOnlyDictionary<string, IDictionary<string, object>>>? _configureGame;
    private readonly Action<string, object, IReadOnlyDictionary<string, IDictionary<string, object>>,
        GameRulesSnapshotDto?, IReadOnlyDictionary<string, CommandDefinitionDto>?>? _configureGamePolicy;
    private readonly IGameScopeFactory _scopeFactory;
    private readonly IGameCommandFactory _commandFactory;
    private readonly TimeSpan _quantum;
    private readonly Func<ICommand, Exception, ICommand> _exceptionHandler;
    private readonly TimeProvider _clock;
    private readonly ServerSnapshotValidatorBuilder _validator = new();

    private int _formatVersion;
    private long _generation;
    private readonly List<PendingGameBuild> _pendingGames = new();
    private PendingGameBuild? _current;
    private bool _completed;

    public RestoredServerBuilder(
        IGameScopeFactory scopeFactory,
        IGameCommandFactory commandFactory,
        TimeSpan quantum,
        Func<ICommand, Exception, ICommand> exceptionHandler,
        TimeProvider? clock = null,
        Action<string, object, IReadOnlyDictionary<string, IDictionary<string, object>>>? configureGame = null,
        Action<string, object, IReadOnlyDictionary<string, IDictionary<string, object>>,
            GameRulesSnapshotDto?, IReadOnlyDictionary<string, CommandDefinitionDto>?>? configureGamePolicy = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantum, TimeSpan.Zero);
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _commandFactory = commandFactory ?? throw new ArgumentNullException(nameof(commandFactory));
        _quantum = quantum;
        _exceptionHandler = exceptionHandler ?? throw new ArgumentNullException(nameof(exceptionHandler));
        _clock = clock ?? TimeProvider.System;
        _configureGame = configureGame;
        _configureGamePolicy = configureGamePolicy;
    }

    public void BeginServer(int formatVersion, long generation)
    {
        _validator.BeginServer(formatVersion, generation);
        _formatVersion = formatVersion;
        _generation = generation;
        _pendingGames.Clear();
        _current = null;
        _completed = false;
    }

    public void BeginGame(string gameId, long generation, string workerId)
    {
        _validator.BeginGame(gameId, generation, workerId);
        _current = new PendingGameBuild(gameId, generation, workerId);
    }

    public void AddObject(GameObjectSnapshotDto item)
    {
        _validator.AddObject(item);
        _current?.Objects.Add(item with { Position = [.. item.Position], Velocity = [.. item.Velocity] });
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        _validator.AddPendingCommand(command);
        _current?.PendingCommands.Add(command);
    }

    public void ConfigureGamePolicy(
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands)
    {
        _validator.ConfigureGamePolicy(rules, commands);
        Guard.When(_current is not null, () =>
        {
            _current!.Rules = rules;
            _current.Commands = commands;
        });
    }

    public void ConfigureSession(GameSessionSnapshotDto session)
    {
        _validator.ConfigureSession(session);
        Guard.When(_current is not null, () => _current!.Session = session);
    }

    public void EndGame()
    {
        _validator.EndGame();
        Guard.When(_current is not null, () =>
        {
            _pendingGames.Add(_current!);
            _current = null;
        });
    }

    public void EndServer()
    {
        _validator.EndServer();
        _completed = true;
    }

    public RestoredServerState Build()
    {
        Guard.Require(_completed && _validator.IsValid, () =>
            new InvalidOperationException(_validator.Errors.Count > 0
                ? string.Join(" ", _validator.Errors)
                : "Snapshot build is incomplete."));

        var games = new Dictionary<string, RestoredGame>(StringComparer.Ordinal);
        var routes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in _pendingGames)
        {
            var scope = _scopeFactory.Create();
            var objects = entry.Objects.ToDictionary(
                item => item.Id,
                item => item.ToProperties(),
                StringComparer.Ordinal);

            _scopeFactory.Execute(scope, new CallbackCommand(() =>
            {
                Ioc.Resolve<App.ICommand>(
                    "IoC.Register",
                    "Game.Object",
                    (Func<object[], object>)(args => objects[(string)args[0]])
                ).Execute();
            }));

            Action applyPolicy = _configureGamePolicy is not null
                ? () => _configureGamePolicy.Invoke(entry.GameId, scope, objects, entry.Rules, entry.Commands)
                : () => _configureGame?.Invoke(entry.GameId, scope, objects);
            applyPolicy();

            var scheduled = new ScheduledGame(
                _quantum,
                _clock,
                inner => new ScopedCommand(_scopeFactory, scope, inner),
                _exceptionHandler);

            foreach (var pending in entry.PendingCommands)
            {
                scheduled.Receive(_commandFactory.Create(pending));
            }

            games.Add(entry.GameId, new RestoredGame(
                entry.GameId, entry.Generation, entry.WorkerId, scope, objects, scheduled, entry.Rules, entry.Commands, entry.Session));
            routes.Add(entry.GameId, entry.WorkerId);
        }

        return new RestoredServerState(_formatVersion, _generation, games, routes);
    }

    private sealed class PendingGameBuild(string gameId, long generation, string workerId)
    {
        public string GameId { get; } = gameId;
        public long Generation { get; } = generation;
        public string WorkerId { get; } = workerId;
        public List<GameObjectSnapshotDto> Objects { get; } = new();
        public List<CommandRequestDto> PendingCommands { get; } = new();
        public GameSessionSnapshotDto? Session { get; set; }
        public GameRulesSnapshotDto? Rules { get; set; }
        public IReadOnlyDictionary<string, CommandDefinitionDto>? Commands { get; set; }
    }

    private sealed class CallbackCommand(Action action) : ICommand
    {
        public void Execute() => action();
    }

    private sealed class ScopedCommand(IGameScopeFactory scopes, object scope, ICommand inner) : ICommand
    {
        public void Execute() => scopes.Execute(scope, inner);
    }
}

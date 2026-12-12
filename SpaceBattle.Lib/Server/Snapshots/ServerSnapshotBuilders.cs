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
        ArgumentNullException.ThrowIfNull(snapshot.Games);
        ArgumentNullException.ThrowIfNull(snapshot.Routes);

        builder.BeginServer(snapshot.FormatVersion, snapshot.Generation);
        var routes = snapshot.Routes ?? new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var game in snapshot.Games ?? Array.Empty<GameSnapshotDto>())
        {
            if (game is null)
            {
                throw new ArgumentException("Снимок игры не может быть null.", nameof(snapshot));
            }

            var workerId = routes.TryGetValue(game.GameId ?? string.Empty, out var routeWorker)
                ? routeWorker
                : string.Empty;

            builder.BeginGame(game.GameId ?? string.Empty, game.Generation, workerId);

            if (game.State.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"Состояние игры '{game.GameId}' должно быть JSON-объектом.", nameof(snapshot));
            }

            var state = game.State.Deserialize<GameStateSnapshotDto>(JsonOptions)
                ?? throw new ArgumentException($"Не удалось прочитать состояние игры '{game.GameId}'.", nameof(snapshot));

            foreach (var obj in state.Objects ?? Array.Empty<GameObjectSnapshotDto>())
            {
                if (obj is null)
                {
                    throw new ArgumentException($"Игровой объект в '{game.GameId}' не может быть null.", nameof(snapshot));
                }

                builder.AddObject(obj.Id ?? string.Empty, obj.Position ?? Array.Empty<int>(), obj.Velocity ?? Array.Empty<int>());
            }

            foreach (var pending in state.PendingCommands ?? Array.Empty<CommandRequestDto>())
            {
                if (pending is null)
                {
                    throw new ArgumentException($"Отложенная команда в '{game.GameId}' не может быть null.", nameof(snapshot));
                }

                builder.AddPendingCommand(pending);
            }

            builder.EndGame();
        }

        builder.EndServer();
    }
}

public sealed class MacroSnapshotBuilder(params IServerSnapshotBuilder[] builders) : IServerSnapshotBuilder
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

    public void AddObject(string objectId, int[] position, int[] velocity)
    {
        foreach (var builder in _builders) builder.AddObject(objectId, position, velocity);
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        foreach (var builder in _builders) builder.AddPendingCommand(command);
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

public sealed class ServerSnapshotValidatorBuilder : IServerSnapshotBuilder
{
    private readonly CommandRequestValidator _commandValidator = new();
    private readonly List<string> _errors = new();
    private readonly HashSet<string> _gameIds = new(StringComparer.Ordinal);
    private HashSet<string> _objectIds = new(StringComparer.Ordinal);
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

        if (formatVersion != ServerSnapshotReader.SupportedFormatVersion)
            _errors.Add($"Unsupported FormatVersion: {formatVersion}.");
        if (generation < 0)
            _errors.Add("Server Generation must be non-negative.");
    }

    public void BeginGame(string gameId, long generation, string workerId)
    {
        EnsureServerOpen();
        if (_currentGameId is not null)
            _errors.Add($"Previous game '{_currentGameId}' was not closed.");

        _currentGameId = gameId;
        _currentGameGeneration = generation;
        _objectIds = new HashSet<string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(gameId))
            _errors.Add("GameId is required.");
        else if (!_gameIds.Add(gameId))
            _errors.Add($"Duplicate GameId '{gameId}'.");

        if (generation < 0)
            _errors.Add($"Game '{gameId}' Generation must be non-negative.");
        if (string.IsNullOrWhiteSpace(workerId))
            _errors.Add($"Game '{gameId}' route workerId is required.");
    }

    public void AddObject(string objectId, int[] position, int[] velocity)
    {
        EnsureGameOpen();
        if (string.IsNullOrWhiteSpace(objectId))
            _errors.Add($"Object Id in game '{_currentGameId}' is required.");
        else if (!_objectIds.Add(objectId))
            _errors.Add($"Duplicate Object Id '{objectId}' in game '{_currentGameId}'.");

        if (position is null || velocity is null || position.Length == 0 || position.Length != velocity.Length)
            _errors.Add($"Object '{objectId}' in game '{_currentGameId}' has invalid Position/Velocity dimensions.");
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        EnsureGameOpen();
        if (command is null)
        {
            _errors.Add($"Pending command in game '{_currentGameId}' is null.");
            return;
        }

        var error = _commandValidator.Validate(command);
        if (error is not null)
            _errors.Add($"Pending command in game '{_currentGameId}': {error}");
        if (!string.Equals(command.GameId, _currentGameId, StringComparison.Ordinal))
            _errors.Add($"Pending command GameId '{command.GameId}' does not match '{_currentGameId}'.");
        if (command.Generation > _currentGameGeneration)
            _errors.Add($"Pending command Generation {command.Generation} exceeds game generation {_currentGameGeneration}.");
    }

    public void EndGame()
    {
        EnsureGameOpen();
        _currentGameId = null;
    }

    public void EndServer()
    {
        EnsureServerOpen();
        if (_currentGameId is not null)
            _errors.Add($"Game '{_currentGameId}' was not closed before EndServer.");
        _serverEnded = true;
    }

    private void EnsureServerOpen()
    {
        if (!_serverStarted || _serverEnded)
            _errors.Add("Server block is not active.");
    }

    private void EnsureGameOpen()
    {
        EnsureServerOpen();
        if (_currentGameId is null)
            _errors.Add("Game block is not active.");
    }
}

public sealed class ServerSnapshotDocumentBuilder : IServerSnapshotBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private int _formatVersion;
    private long _generation;
    private readonly List<GameSnapshotDto> _games = new();
    private readonly Dictionary<string, string> _routes = new(StringComparer.Ordinal);
    private string? _currentGameId;
    private long _currentGameGeneration;
    private List<GameObjectSnapshotDto>? _currentObjects;
    private List<CommandRequestDto>? _currentPending;
    private bool _completed;

    public void BeginServer(int formatVersion, long generation)
    {
        _formatVersion = formatVersion;
        _generation = generation;
        _games.Clear();
        _routes.Clear();
        _currentGameId = null;
        _completed = false;
    }

    public void BeginGame(string gameId, long generation, string workerId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            throw new ArgumentException("GameId is required.", nameof(gameId));

        _currentGameId = gameId;
        _currentGameGeneration = generation;
        _currentObjects = new List<GameObjectSnapshotDto>();
        _currentPending = new List<CommandRequestDto>();
        _routes[gameId] = workerId;
    }

    public void AddObject(string objectId, int[] position, int[] velocity)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(velocity);
        if (_currentObjects is null)
            throw new InvalidOperationException("Call BeginGame before AddObject.");

        _currentObjects.Add(new GameObjectSnapshotDto(objectId, (int[])position.Clone(), (int[])velocity.Clone()));
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_currentPending is null)
            throw new InvalidOperationException("Call BeginGame before AddPendingCommand.");

        _currentPending.Add(command);
    }

    public void EndGame()
    {
        if (_currentGameId is null || _currentObjects is null || _currentPending is null)
            throw new InvalidOperationException("No active game to close.");

        var state = new GameStateSnapshotDto(_currentObjects, _currentPending);
        var stateJson = JsonSerializer.SerializeToElement(state, JsonOptions);
        _games.Add(new GameSnapshotDto(_currentGameId, _currentGameGeneration, stateJson));
        _currentGameId = null;
        _currentObjects = null;
        _currentPending = null;
    }

    public void EndServer()
    {
        if (_currentGameId is not null)
            throw new InvalidOperationException("Close the active game before EndServer.");

        _completed = true;
    }

    public ServerSnapshotDto Build()
    {
        if (!_completed)
            throw new InvalidOperationException("Snapshot build is not completed.");

        return new ServerSnapshotDto(_formatVersion, _generation, _games.ToArray(), new Dictionary<string, string>(_routes, StringComparer.Ordinal));
    }

    public string ToJson() => new JsonServerSnapshotSerializer().Serialize(Build());
}

public sealed class RestoredServerBuilder : IServerSnapshotBuilder
{
    private readonly Action<string, object, IReadOnlyDictionary<string, IDictionary<string, object>>>? _configureGame;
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
        Action<string, object, IReadOnlyDictionary<string, IDictionary<string, object>>>? configureGame = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantum, TimeSpan.Zero);
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _commandFactory = commandFactory ?? throw new ArgumentNullException(nameof(commandFactory));
        _quantum = quantum;
        _exceptionHandler = exceptionHandler ?? throw new ArgumentNullException(nameof(exceptionHandler));
        _clock = clock ?? TimeProvider.System;
        _configureGame = configureGame;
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

    public void AddObject(string objectId, int[] position, int[] velocity)
    {
        _validator.AddObject(objectId, position, velocity);
        _current?.Objects.Add(new GameObjectSnapshotDto(objectId, (int[])position.Clone(), (int[])velocity.Clone()));
    }

    public void AddPendingCommand(CommandRequestDto command)
    {
        _validator.AddPendingCommand(command);
        _current?.PendingCommands.Add(command);
    }

    public void EndGame()
    {
        _validator.EndGame();
        if (_current is not null)
        {
            _pendingGames.Add(_current);
            _current = null;
        }
    }

    public void EndServer()
    {
        _validator.EndServer();
        _completed = true;
    }

    public RestoredServerState Build()
    {
        if (!_completed || !_validator.IsValid)
        {
            var reason = _validator.Errors.Count > 0
                ? string.Join(" ", _validator.Errors)
                : "Snapshot build is incomplete.";
            throw new InvalidOperationException(reason);
        }

        var games = new Dictionary<string, RestoredGame>(StringComparer.Ordinal);
        var routes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in _pendingGames)
        {
            var scope = _scopeFactory.Create();
            var objects = entry.Objects.ToDictionary(
                item => item.Id,
                item => (IDictionary<string, object>)new Dictionary<string, object>
                {
                    ["Position"] = new NVector(item.Position),
                    ["Velocity"] = new NVector(item.Velocity)
                },
                StringComparer.Ordinal);

            _scopeFactory.Execute(scope, new CallbackCommand(() =>
            {
                Ioc.Resolve<App.ICommand>(
                    "IoC.Register",
                    "Game.Object",
                    (Func<object[], object>)(args => objects[(string)args[0]])
                ).Execute();
            }));

            _configureGame?.Invoke(entry.GameId, scope, objects);
            var scheduled = new ScheduledGame(
                _quantum,
                _clock,
                inner => new ScopedCommand(_scopeFactory, scope, inner),
                _exceptionHandler);

            foreach (var pending in entry.PendingCommands)
            {
                scheduled.Receive(_commandFactory.Create(pending));
            }

            games.Add(entry.GameId, new RestoredGame(entry.GameId, entry.Generation, entry.WorkerId, scope, objects, scheduled));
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

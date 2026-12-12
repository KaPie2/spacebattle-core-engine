using System.Collections.Concurrent;
using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class ServerMigrationService : IMigrationSourceGameHost
{
    private readonly MigrationOptions _settings;
    private readonly GameServerOptions _options;
    private readonly GameServerRuntime _runtime;
    private readonly ConfiguredGameFactory _games;
    private readonly CommandSubmissionService _submissions;
    private readonly ConfiguredRequestValidator _validator;
    private readonly HttpMigrationTransport _transport;
    private readonly RemoteGameMigrationCoordinator _coordinator;
    private readonly RemoteMigrationTargetReceiver _target;
    private readonly ConcurrentDictionary<string, string> _moved = new();
    private readonly ConcurrentDictionary<string, byte> _moving = new();
    private readonly ConcurrentDictionary<string, string> _packages = new();
    private readonly SemaphoreSlim _outgoing = new(1, 1);
    private readonly object _configuration = new();
    private readonly SemaphoreSlim _forwarding = new(32, 32);
    private volatile bool _stopping;
    public void StopAccepting() => _stopping = true;

    public ServerMigrationService(MigrationOptions settings, GameServerOptions options, GameServerRuntime runtime,
        ConfiguredGameFactory games, ConfiguredRequestValidator validator, CommandSubmissionService submissions,
        HttpMigrationTransport transport)
    {
        _settings = settings; _options = options; _runtime = runtime; _games = games;
        _validator = validator; _submissions = submissions; _transport = transport;
        _coordinator = new(this, transport);
        _target = new(Activate);
    }

    public async Task<MigrationResult> TransferAsync(string gameId, string target)
    {
        if (_stopping) throw new InvalidOperationException(SubmissionReasons.ServerStopped);
        if (!_transport.HasPeer(target)) throw new ArgumentException("Unknown peer.");
        if (!await _outgoing.WaitAsync(0)) throw new InvalidOperationException("Another transfer is in progress.");
        try
        {
            return await _coordinator.MigrateOutAsync(gameId, target, TimeSpan.FromMilliseconds(_settings.TimeoutMilliseconds));
        }
        finally { _outgoing.Release(); }
    }
    public async Task<MigrationResult> ReconcileAsync(string operationId)
    {
        if (!await _outgoing.WaitAsync(0)) throw new InvalidOperationException("Another transfer is in progress.");
        try { return await _coordinator.ReconcileIndeterminateAsync(operationId, TimeSpan.FromMilliseconds(_settings.TimeoutMilliseconds)); }
        finally { _outgoing.Release(); }
    }
    public RemoteMigrationAck Accept(GameMigrationPackage package)
    {
        if (_stopping) return new(package.OperationId, RemoteAckStatus.Rejected, SubmissionReasons.ServerStopped);
        if (string.IsNullOrWhiteSpace(package.OperationId)) return new("", RemoteAckStatus.Rejected, "OperationId is required.");
        if (package.TargetServerId != _settings.ServerId || !_transport.HasPeer(package.SourceServerId))
            return new(package.OperationId, RemoteAckStatus.Rejected, "Unexpected source or target.");
        var fingerprint = JsonSerializer.Serialize(package);
        if (_packages.GetOrAdd(package.OperationId, fingerprint) != fingerprint)
            return new(package.OperationId, RemoteAckStatus.Rejected, "OperationId has different content.");
        return _target.Accept(package);
    }
    public RemoteOperationLookupStatus Resolve(string operationId) => _target.RejectIfUnknown(operationId);
    public CommandAcceptedResponseDto SubmitForwarded(CommandRequestDto request) =>
        _stopping ? new(false, SubmissionReasons.ServerStopped, request.CommandId) :
        _moved.ContainsKey(request.GameId) || _moving.ContainsKey(request.GameId)
            ? new(false, "Game is being transferred.", request.CommandId) : _submissions.Submit(request);
    public async Task<CommandAcceptedResponseDto> SubmitAsync(CommandRequestDto request)
    {
        if (_stopping) return new(false, SubmissionReasons.ServerStopped, request.CommandId);
        if (_moving.ContainsKey(request.GameId)) return new(false, "Game is being transferred.", request.CommandId);
        if (!_moved.TryGetValue(request.GameId, out var target)) return _submissions.Submit(request);
        if (request.ResultChannelId is not null)
            return new(false, "Result channel cannot follow a transferred game.", request.CommandId);
        if (!await _forwarding.WaitAsync(0)) return new(false, SubmissionReasons.QueueFull, request.CommandId);
        try { return await _transport.ForwardAsync(target, request); }
        finally { _forwarding.Release(); }
    }

    public GameMigrationPackage PrepareExport(string gameId, string target, string operationId)
    {
        if (_moved.ContainsKey(gameId) || !_moving.TryAdd(gameId, 0)) throw new InvalidOperationException("Game has already moved or is moving.");
        try
        {
            using var deadline = new CancellationTokenSource(_settings.TimeoutMilliseconds);
            var snapshot = _runtime.PauseAndCaptureAsync(gameId, () =>
            {
                lock (_configuration)
                {
                    var game = _options.Games.Single(game => game.Id == gameId);
                    return _games.CaptureStopped([game], _options.WorkerCount).Games.Single();
                }
            }, deadline.Token).GetAwaiter().GetResult();
            return new(operationId, gameId, _settings.ServerId, target, snapshot.Generation, snapshot.State, []);
        }
        catch { _moving.TryRemove(gameId, out _); throw; }
    }
    public void ResumeExportedGame(string gameId)
    {
        _runtime.ResumeGame(gameId);
        _moving.TryRemove(gameId, out _);
    }
    public void FinalizeExportWithProxy(string gameId, string target, RemoteGameProxy proxy)
    {
        _moved[gameId] = target;
        _moving.TryRemove(gameId, out _);
        lock (_configuration) _options.Games.RemoveAll(game => game.Id == gameId);
        // Forward at the DTO boundary, before commands acquire local IoC/WS resources.
    }
    public void EnsureSnapshotSafe()
    {
        if (!_moving.IsEmpty) throw new InvalidOperationException("Cannot save a server with an unresolved migration.");
    }
    private bool Activate(GameMigrationPackage package)
    {
        if (_runtime.TryGet(package.GameId, out _) || package.PendingCommands is null || package.PendingCommands.Count != 0) return false;
        try
        {
            var snapshot = new ServerSnapshotDto(1, 0,
                [new(package.GameId, package.Generation, package.State)], new Dictionary<string, string> { [package.GameId] = "worker-1" });
            var validation = new ServerSnapshotValidatorBuilder();
            ServerSnapshotReader.Read(snapshot, validation);
            if (!validation.IsValid) return false;
            var state = package.State.Deserialize<GameStateSnapshotDto>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            if (state.PendingCommands?.Count > 0) return false;
            var game = new GameOptions
            {
                Id = package.GameId,
                Generation = package.Generation,
                Objects = state.Objects.Select(obj => new MovingObjectOptions { Id = obj.Id, Position = obj.Position, Velocity = obj.Velocity }).ToList()
            };
            var session = _games.Create(game);
            _validator.AddGame(game.Id, game.Generation);
            _runtime.AddGameAsync(session).GetAwaiter().GetResult();
            lock (_configuration) _options.Games.Add(game);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException) { return false; }
    }
}

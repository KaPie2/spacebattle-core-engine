using System.Security.Cryptography;
using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class ServerMigrationService : IMigrationSourceGameHost
{
    private readonly GameServerOptions _options;
    private readonly GameServerRuntime _runtime;
    private readonly ConfiguredGameFactory _games;
    private readonly CommandSubmissionService _submissions;
    private readonly ConfiguredRequestValidator _validator;
    private readonly HttpMigrationTransport _transport;
    private readonly RemoteMigrationCoordinator _coordinator;
    private readonly int _timeout;
    private readonly GameModeRegistry? _modes;
    private readonly Dictionary<string, RemoteGameProxy> _moved = new();
    private readonly ResultChannelRegistry? _results;
    private readonly CancellationTokenSource _stopProxy = new();
    private readonly Dictionary<string, (string Id, string Target)> _exporting = new();
    private readonly Dictionary<string, (byte[] Fingerprint, RemoteMigrationAck Ack)> _decisions = new();
    private readonly SemaphoreSlim _forwarding;
    private bool _stopping;
    private object Gate => _options.GameGate;

    public ServerMigrationService(MigrationOptions settings, GameServerOptions options, GameServerRuntime runtime,
        ConfiguredGameFactory games, ConfiguredRequestValidator validator, CommandSubmissionService submissions,
        HttpMigrationTransport transport, GameModeRegistry? modes = null, ResultChannelRegistry? results = null)
    {
        _options = options;
        _runtime = runtime;
        _games = games;
        _validator = validator;
        _submissions = submissions;
        _transport = transport;
        _modes = modes;
        _results = results;
        _coordinator = new(this, transport, (result, error) =>
            Console.Error.WriteLine($"Transfer {result.OperationId} game={result.GameId} target={result.TargetServerId}: {error}"));
        _timeout = settings.TimeoutMilliseconds;
        _forwarding = new(options.LateCommandCapacity, options.LateCommandCapacity);
    }

    public void StopAccepting()
    {
        lock (Gate) _stopping = true;
        _stopProxy.Cancel();
        _modes?.StopAll();
    }

    public void EnsureSnapshotSafe()
    {
        lock (Gate)
            Guard.Reject(_exporting.Count != 0 && !string.IsNullOrWhiteSpace(_options.SaveSnapshotPath),
                () => new InvalidOperationException("Cannot save a server with an unresolved migration."));
    }

    public string? ExportTarget(string gameId)
    {
        lock (Gate) return _exporting.TryGetValue(gameId, out var operation) ? operation.Target : null;
    }

    public async Task<MigrationResult> TransferFromMonitorAsync(string gameId, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var pendingId = ResolvePendingExportId(gameId, target);
        return pendingId is not null
            ? await ReconcileWithDeadlineAsync(pendingId)
            : await StartFromMonitorAsync(gameId, target);
    }

    private string? ResolvePendingExportId(string gameId, string target)
    {
        lock (Gate)
        {
            var found = _exporting.TryGetValue(gameId, out var pending);
            Guard.Reject(found && pending.Target != target, () => new InvalidOperationException(SubmissionReasons.Migrating));
            return found ? pending.Id : null;
        }
    }

    private async Task<MigrationResult> StartFromMonitorAsync(string gameId, string target)
    {
        // Check the authenticated path before stopping the bot or closing command intake.
        await _transport.QueryStatusAsync(target, Guid.NewGuid().ToString("N"), CancellationToken.None);
        var result = await TransferAsync(gameId, target);
        return result.Status != MigrationStatus.Indeterminate
            ? result
            : await ReconcileWithDeadlineAsync(result.OperationId);
    }

    private async Task<MigrationResult> ReconcileWithDeadlineAsync(string operationId)
    {
        using var deadline = new CancellationTokenSource(_timeout);
        return await _coordinator.ReconcileAsync(operationId, deadline.Token, _transport.QueryStatusAsync, retryMissing: true);
    }

    public async Task<MigrationResult> TransferAsync(string gameId, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        Guard.Require(_transport.HasPeer(target), () => new ArgumentException("Unknown peer."));
        using var deadline = new CancellationTokenSource(_timeout);
        return await _coordinator.TransferAsync(gameId, target, deadline.Token);
    }

    public async Task<MigrationResult> ReconcileAsync(string operationId)
    {
        using var deadline = new CancellationTokenSource(_timeout);
        return await _coordinator.ReconcileAsync(operationId, deadline.Token);
    }

    public async Task<MigrationResult> ResolveFromMonitorAsync(string operationId)
    {
        using var deadline = new CancellationTokenSource(_timeout);
        return await _coordinator.ReconcileAsync(operationId, deadline.Token, _transport.ResolveAsync);
    }

    public async Task<GameMigrationPackage> PrepareExportAsync(string gameId, string target, string operationId,
        CancellationToken token)
    {
        GameOptions game;
        lock (Gate)
        {
            Guard.Reject(_stopping, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
            game = _options.Games.SingleOrDefault(g => g.Id == gameId) ?? throw new KeyNotFoundException(gameId);
            Guard.Reject(_runtime.IsChanging(gameId), () => new InvalidOperationException(SubmissionReasons.ChangingGame));
            Guard.Require(_exporting.TryAdd(gameId, (operationId, target)), () => new InvalidOperationException(SubmissionReasons.Migrating));
        }
        var paused = false;
        GameModeSnapshotDto? mode = null;
        try
        {
            mode = _modes?.PauseForExport(gameId);
            await _runtime.PauseForExportAsync(gameId, operationId, token);
            paused = true;
            var state = _games.CaptureDrained(gameId);
            token.ThrowIfCancellationRequested();
            return new(operationId, gameId, _options.ServerId, target, game.Generation, state,
                ServerSnapshotReader.SupportedFormatVersion,
                mode is { Name: "realtime", Opponent: "manual" } ? null : mode,
                _games.CaptureInitialObjects(gameId));
        }
        catch
        {
            lock (Gate)
            {
                Guard.When(paused, () => _runtime.FinishExport(gameId, operationId, false));
                _exporting.Remove(gameId);
                Guard.When(mode is not null, () => _modes!.Resume(gameId));
            }
            throw;
        }
    }

    public void ResumeExportedGame(string gameId, string operationId)
    {
        lock (Gate)
        {
            _runtime.FinishExport(gameId, operationId, false);
            _exporting.Remove(gameId);
            _modes?.Resume(gameId);
        }
    }

    public void FinalizeExportWithProxy(string gameId, string target, string operationId)
    {
        lock (Gate)
        {
            _runtime.FinishExport(gameId, operationId, true);
            _games.Detach(gameId);
            _modes?.Detach(gameId);
            _options.Games.RemoveAll(game => game.Id == gameId);
            _moved[gameId] = new RemoteGameProxy(gameId, target, _transport, _results, _forwarding, _timeout, _stopProxy.Token);
            _exporting.Remove(gameId);
        }
    }

    public RemoteMigrationAck Accept(GameMigrationPackage package)
    {
        var id = package.OperationId;
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(package));
        lock (Gate)
        {
            return _decisions.TryGetValue(id, out var previous)
                ? DuplicateDecision(id, previous, fingerprint)
                : AcceptNew(package, id, fingerprint);
        }
    }

    private static RemoteMigrationAck DuplicateDecision(
        string id,
        (byte[] Fingerprint, RemoteMigrationAck Ack) previous,
        byte[] fingerprint) =>
        previous.Ack.Status == RemoteAckStatus.Rejected
            ? previous.Ack
            : previous.Fingerprint.SequenceEqual(fingerprint)
                ? new(id, RemoteAckStatus.AlreadyAccepted)
                : new(id, RemoteAckStatus.Rejected, "OperationId has different content.");

    private RemoteMigrationAck AcceptNew(GameMigrationPackage package, string id, byte[] fingerprint)
    {
        RemoteMigrationAck ack;
        try
        {
            package.ValidateFor(_options.ServerId);
            Guard.Reject(_stopping || !_transport.HasPeer(package.SourceServerId) || _runtime.TryGet(package.GameId, out _),
                () => new InvalidOperationException("Destination unavailable, unknown peer or duplicate game."));
            Activate(package);
            ack = new(id, RemoteAckStatus.Accepted);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException)
        {
            ack = new(id, RemoteAckStatus.Rejected, error.Message);
        }
        _decisions.Add(id, (fingerprint, ack));
        return ack;
    }

    public IReadOnlyDictionary<string, string> PendingExports()
    {
        lock (Gate) return _exporting.ToDictionary(pair => pair.Key, pair => pair.Value.Id);
    }

    public RemoteOperationLookupStatus Status(string operationId)
    {
        lock (Gate)
        {
            return !_decisions.TryGetValue(operationId, out var decision)
                ? RemoteOperationLookupStatus.NotFound
                : decision.Ack.Status == RemoteAckStatus.Accepted
                    ? RemoteOperationLookupStatus.Completed
                    : RemoteOperationLookupStatus.Rejected;
        }
    }

    // An explicit negative decision fences off any delayed POST for the same operation.
    public RemoteOperationLookupStatus Resolve(string operationId)
    {
        lock (Gate)
        {
            _decisions.TryAdd(operationId, ([], new(operationId, RemoteAckStatus.Rejected, "Operation closed.")));
            return Status(operationId);
        }
    }

    private void Activate(GameMigrationPackage package)
    {
        var savedMode = package.Mode ?? new("realtime", "manual");
        var mode = GameModeRegistry.CreateMode(savedMode);
        // Legacy peers only send current objects. In that case Create supplies the baseline.
        var baseline = package.InitialObjects is { } initial
            ? new GameSessionSnapshotDto(savedMode, null, initial)
            : null;
        var validator = new ServerSnapshotValidatorBuilder();
        validator.BeginServer(package.FormatVersion, 0);
        validator.BeginGame(package.GameId, package.Generation, _options.ServerId);
        foreach (var item in package.State.Objects)
            validator.AddObject(item ?? throw new ArgumentException("Missing ship."));
        validator.ConfigureGamePolicy(package.State.Rules, package.State.Commands);
        Guard.When(baseline is not null, () => validator.ConfigureSession(baseline!));
        validator.EndGame();
        validator.EndServer();
        Guard.Require(validator.IsValid, () => new ArgumentException(string.Join(" ", validator.Errors)));
        var game = ServerRecoveryBootstrap.FromState(package.GameId, package.Generation, package.State);
        new GameServerOptions { Games = [game] }.Validate();
        var session = _games.Create(game, package.State.Rules, package.State.Commands) with { Publish = _games.Publish };
        try
        {
            Guard.When(baseline is not null, () => _games.RestoreSession(game.Id, baseline!));
            _runtime.ImportGame(session);
        }
        catch
        {
            _games.Detach(game.Id);
            throw;
        }
        _validator.SetGeneration(game);
        _options.Games.Add(game);
        _moved.Remove(game.Id);
        _modes?.Resume(game.Id, mode);
    }

    public CommandAcceptedResponseDto SubmitForwarded(RemoteCommandEnvelope request)
    {
        lock (Gate)
        {
            // Never proxy recursively. The local registry rejects games that have moved again.
            return _stopping
                ? new(false, SubmissionReasons.ServerStopped, request.CommandId)
                : _submissions.Submit(new(request.GameId, request.Command, request.Arguments,
                    request.Generation, request.CommandId));
        }
    }

    internal RemoteGameProxy? Proxy(string id)
    {
        lock (Gate) return _moved.GetValueOrDefault(id);
    }

    internal string[] ProxyIds()
    {
        lock (Gate) return _moved.Keys.ToArray();
    }

    internal IResult ReceiveProxy(ProxySubmission request) =>
        new ProxyResultStream(request, _results, channel =>
        {
            lock (Gate)
            {
                return _stopping ? new(false, SubmissionReasons.ServerStopped) :
                    !_runtime.TryGet(request.GameId, out _) ? new(false, SubmissionReasons.UnknownGame) :
                    _exporting.ContainsKey(request.GameId) ? new(false, SubmissionReasons.Migrating) :
                    request.Program is { } program && request.Command is null && _modes is not null
                        ? _modes.StartProgram(request.GameId, program with { ResultChannelId = channel })
                        : SubmitSingleProxyCommand(request, channel);
            }
        });

    private GameProgramResponseDto SubmitSingleProxyCommand(ProxySubmission request, string? channel)
    {
        return Guard.Match(
            request.Command is { } command && request.Program is null && command.GameId == request.GameId,
            () =>
            {
                var commandWithChannel = request.Command! with { ResultChannelId = channel };
                var accepted = _submissions.Submit(commandWithChannel);
                return new GameProgramResponseDto(accepted.Accepted, accepted.Reason, accepted.Accepted ? [commandWithChannel.CommandId!] : null);
            },
            () => new GameProgramResponseDto(false, SubmissionReasons.InvalidArguments));
    }

    public async Task<CommandAcceptedResponseDto> SubmitAsync(CommandRequestDto request)
    {
        RemoteGameProxy? proxy = null;
        var localResponse = (CommandAcceptedResponseDto?)null;
        lock (Gate)
        {
            localResponse = _stopping
                ? new(false, SubmissionReasons.ServerStopped, request.CommandId)
                : string.IsNullOrWhiteSpace(request.GameId) || !_moved.TryGetValue(request.GameId, out proxy)
                    ? _submissions.Submit(request)
                    : null;
        }
        return localResponse ?? await proxy!.SubmitAsync(request);
    }
}

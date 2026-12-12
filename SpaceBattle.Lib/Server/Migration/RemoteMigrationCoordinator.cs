using System.Collections.Concurrent;

namespace SpaceBattle.Lib.Server;

/// <summary>Неблокирующая прокси-заглушка на старом сервере для пересылки поздних команд на целевой сервер.</summary>
public sealed class RemoteGameProxy : IScheduledGame
{
    private readonly string _gameId;
    private readonly string _targetServerId;
    private readonly IRemoteMigrationTransport _transport;
    private readonly int _capacity;
    private readonly int _maxRetries;
    private readonly Action<RemoteCommandEnvelope>? _onDropped;
    private readonly ConcurrentQueue<RemoteCommandEnvelope> _pending = new();
    private int _queuedCount;
    private int _headAttempts;
    private volatile bool _closed;

    public RemoteGameProxy(
        string gameId,
        string targetServerId,
        IRemoteMigrationTransport transport,
        int capacity = 64,
        int maxRetries = 5,
        Action<RemoteCommandEnvelope>? onDropped = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetServerId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRetries);

        _gameId = gameId;
        _targetServerId = targetServerId;
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _capacity = capacity;
        _maxRetries = maxRetries;
        _onDropped = onDropped;
    }

    public bool HasWork => Volatile.Read(ref _queuedCount) > 0;

    public bool TryEnqueueLateCommand(RemoteCommandEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (_closed || !string.Equals(envelope.GameId, _gameId, StringComparison.Ordinal))
        {
            return false;
        }

        while (true)
        {
            int current = Volatile.Read(ref _queuedCount);
            if (current >= _capacity)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _queuedCount, current + 1, current) == current)
            {
                _pending.Enqueue(envelope);
                return true;
            }
        }
    }

    public void Close() => _closed = true;

    public void Execute()
    {
        if (!_pending.TryPeek(out var head))
        {
            return;
        }

        if (_transport.TryForwardCommand(_targetServerId, head))
        {
            if (_pending.TryDequeue(out _))
            {
                Interlocked.Decrement(ref _queuedCount);
            }
            _headAttempts = 0;
            return;
        }

        _headAttempts++;
        if (_headAttempts >= _maxRetries && _pending.TryDequeue(out var dropped))
        {
            Interlocked.Decrement(ref _queuedCount);
            _headAttempts = 0;
            _onDropped?.Invoke(dropped);
        }
    }
}

/// <summary>Приёмник миграции на целевом сервере: гарантирует идемпотентность по OperationId и одного владельца игры.</summary>
public sealed class RemoteMigrationTargetReceiver
{
    private readonly object _gate = new();
    private readonly Func<GameMigrationPackage, bool> _activateGame;
    private readonly Dictionary<string, RemoteOperationLookupStatus> _operations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeGameIds = new(StringComparer.Ordinal);

    public RemoteMigrationTargetReceiver(Func<GameMigrationPackage, bool> activateGame)
    {
        _activateGame = activateGame ?? throw new ArgumentNullException(nameof(activateGame));
    }

    public RemoteMigrationAck Accept(GameMigrationPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (string.IsNullOrWhiteSpace(package.OperationId) || string.IsNullOrWhiteSpace(package.GameId) ||
            string.IsNullOrWhiteSpace(package.SourceServerId) || string.IsNullOrWhiteSpace(package.TargetServerId) ||
            package.Generation < 0)
        {
            return new RemoteMigrationAck(package.OperationId ?? string.Empty, RemoteAckStatus.Rejected, "Invalid migration package.");
        }

        lock (_gate)
        {
            if (_operations.TryGetValue(package.OperationId, out var existing))
            {
                return existing == RemoteOperationLookupStatus.Completed
                    ? new RemoteMigrationAck(package.OperationId, RemoteAckStatus.AlreadyAccepted)
                    : new RemoteMigrationAck(package.OperationId, RemoteAckStatus.Rejected, "Operation already rejected.");
            }

            if (_activeGameIds.Contains(package.GameId))
            {
                _operations[package.OperationId] = RemoteOperationLookupStatus.Rejected;
                return new RemoteMigrationAck(package.OperationId, RemoteAckStatus.Rejected, $"Game '{package.GameId}' is already active on target.");
            }

            if (!_activateGame(package))
            {
                _operations[package.OperationId] = RemoteOperationLookupStatus.Rejected;
                return new RemoteMigrationAck(package.OperationId, RemoteAckStatus.Rejected, "Target rejected game activation.");
            }

            _activeGameIds.Add(package.GameId);
            _operations[package.OperationId] = RemoteOperationLookupStatus.Completed;
            return new RemoteMigrationAck(package.OperationId, RemoteAckStatus.Accepted);
        }
    }

    public RemoteOperationLookupStatus GetStatus(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
        {
            return _operations.TryGetValue(operationId, out var status)
                ? status
                : RemoteOperationLookupStatus.NotFound;
        }
    }

    // Resolve a lost request with a terminal tombstone, excluding delayed activation.
    public RemoteOperationLookupStatus RejectIfUnknown(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
        {
            if (!_operations.ContainsKey(operationId)) _operations[operationId] = RemoteOperationLookupStatus.Rejected;
            return _operations[operationId];
        }
    }
}

/// <summary>Координатор межсерверного переноса без сетевых блокировок (timeout -> Indeterminate).</summary>
public sealed class RemoteGameMigrationCoordinator
{
    private readonly IMigrationSourceGameHost _sourceHost;
    private readonly IRemoteMigrationTransport _transport;
    private readonly ConcurrentDictionary<string, OperationRecord> _operations = new(StringComparer.Ordinal);

    public RemoteGameMigrationCoordinator(
        IMigrationSourceGameHost sourceHost,
        IRemoteMigrationTransport transport)
    {
        _sourceHost = sourceHost ?? throw new ArgumentNullException(nameof(sourceHost));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public async Task<MigrationResult> MigrateOutAsync(
        string gameId,
        string targetServerId,
        TimeSpan timeout,
        int proxyCapacity = 64,
        int maxForwardRetries = 5,
        Action<RemoteCommandEnvelope>? onDropped = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetServerId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        var operationId = Guid.NewGuid().ToString("N");
        // Снимок и заморозка делаются до сетевого вызова, чтобы не держать блокировки через сеть (без deadlock).
        var package = _sourceHost.PrepareExport(gameId, targetServerId, operationId);
        var record = new OperationRecord(operationId, gameId, targetServerId, proxyCapacity, maxForwardRetries, onDropped)
        {
            Status = MigrationStatus.Indeterminate
        };
        _operations[operationId] = record;

        using var opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        opCts.CancelAfter(timeout);

        try
        {
            var ack = await _transport.SendMigrationAsync(package, opCts.Token).ConfigureAwait(false);
            if (ack.OperationId != operationId) throw new IOException("Acknowledgement refers to another operation.");
            if (ack.Status is RemoteAckStatus.Accepted or RemoteAckStatus.AlreadyAccepted)
            {
                return CompleteMigration(record);
            }

            _sourceHost.ResumeExportedGame(gameId);
            record.Status = MigrationStatus.Rejected;
            return new MigrationResult(operationId, gameId, targetServerId, MigrationStatus.Rejected, ack.Reason);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException)
        {
            // Тайм-аут или сетевой сбой означает неопределённый исход, а не автоматический откат.
            record.Status = MigrationStatus.Indeterminate;
            return new MigrationResult(operationId, gameId, targetServerId, MigrationStatus.Indeterminate, ex.Message);
        }
    }

    public async Task<MigrationResult> ReconcileIndeterminateAsync(
        string operationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        if (!_operations.TryGetValue(operationId, out var record))
        {
            throw new KeyNotFoundException($"Операция миграции '{operationId}' не найдена.");
        }

        if (record.Status != MigrationStatus.Indeterminate)
        {
            return new MigrationResult(record.OperationId, record.GameId, record.TargetServerId, record.Status, Proxy: record.Proxy);
        }

        using var opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        opCts.CancelAfter(timeout);

        try
        {
            var status = await _transport.QueryStatusAsync(record.TargetServerId, operationId, opCts.Token).ConfigureAwait(false);
            if (status == RemoteOperationLookupStatus.Completed)
            {
                return CompleteMigration(record);
            }

            _sourceHost.ResumeExportedGame(record.GameId);
            record.Status = MigrationStatus.Rejected;
            return new MigrationResult(record.OperationId, record.GameId, record.TargetServerId, MigrationStatus.Rejected);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException)
        {
            return new MigrationResult(record.OperationId, record.GameId, record.TargetServerId, MigrationStatus.Indeterminate, ex.Message);
        }
    }

    private MigrationResult CompleteMigration(OperationRecord record)
    {
        var proxy = new RemoteGameProxy(
            record.GameId,
            record.TargetServerId,
            _transport,
            record.ProxyCapacity,
            record.MaxForwardRetries,
            record.OnDropped);
        _sourceHost.FinalizeExportWithProxy(record.GameId, record.TargetServerId, proxy);
        record.Proxy = proxy;
        record.Status = MigrationStatus.Completed;
        return new MigrationResult(record.OperationId, record.GameId, record.TargetServerId, MigrationStatus.Completed, Proxy: proxy);
    }

    private sealed class OperationRecord(
        string operationId,
        string gameId,
        string targetServerId,
        int proxyCapacity,
        int maxForwardRetries,
        Action<RemoteCommandEnvelope>? onDropped)
    {
        public string OperationId { get; } = operationId;
        public string GameId { get; } = gameId;
        public string TargetServerId { get; } = targetServerId;
        public int ProxyCapacity { get; } = proxyCapacity;
        public int MaxForwardRetries { get; } = maxForwardRetries;
        public Action<RemoteCommandEnvelope>? OnDropped { get; } = onDropped;
        public MigrationStatus Status { get; set; }
        public RemoteGameProxy? Proxy { get; set; }
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpaceBattle.Lib.Server;

[JsonConverter(typeof(JsonStringEnumConverter<MigrationStatus>))]
public enum MigrationStatus
{
    Completed,
    Rejected,
    Indeterminate
}

public enum RemoteAckStatus
{
    Accepted,
    AlreadyAccepted,
    Rejected
}

public enum RemoteOperationLookupStatus
{
    NotFound,
    Completed,
    Rejected
}

public sealed record GameModeSnapshotDto(string Name, string Opponent);

public sealed record GameMigrationPackage(
    string OperationId,
    string GameId,
    string SourceServerId,
    string TargetServerId,
    [property: JsonRequired] long Generation,
    GameStateSnapshotDto State,
    [property: JsonRequired] int FormatVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GameModeSnapshotDto? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GameObjectSnapshotDto>? InitialObjects = null)
{
    // Validate before allocating a game scope. The destination chooses its own worker.
    public void ValidateFor(string serverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentException.ThrowIfNullOrWhiteSpace(OperationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(GameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(SourceServerId);
        if (TargetServerId != serverId || SourceServerId == serverId)
            throw new ArgumentException("Invalid migration destination.");
        if (FormatVersion != ServerSnapshotReader.SupportedFormatVersion || Generation < 0)
            throw new ArgumentException("Invalid snapshot version or game generation.");
        if (State?.Objects is null || State.PendingCommands is { Count: > 0 })
            throw new ArgumentException("Migration requires a snapshot after draining the game.");
    }
}

public sealed record RemoteMigrationAck(
    string OperationId,
    [property: JsonRequired] RemoteAckStatus Status,
    string? Reason = null);

public sealed record RemoteCommandEnvelope(
    string GameId,
    string Command,
    JsonElement Arguments,
    [property: JsonRequired] long Generation,
    string? CommandId = null);

public sealed record MigrationResult(
    string OperationId,
    string GameId,
    string TargetServerId,
    [property: JsonRequired] MigrationStatus Status,
    string? Reason = null)
{
    private static readonly Dictionary<RemoteAckStatus, MigrationStatus> StatusByAck = new()
    {
        [RemoteAckStatus.Accepted] = MigrationStatus.Completed,
        [RemoteAckStatus.AlreadyAccepted] = MigrationStatus.Completed,
        [RemoteAckStatus.Rejected] = MigrationStatus.Rejected
    };

    private static readonly Dictionary<RemoteOperationLookupStatus, MigrationStatus> StatusByLookup = new()
    {
        [RemoteOperationLookupStatus.Completed] = MigrationStatus.Completed,
        [RemoteOperationLookupStatus.Rejected] = MigrationStatus.Rejected
    };

    public static MigrationResult FromAck(GameMigrationPackage package, RemoteMigrationAck? ack)
    {
        if (ack is null || ack.OperationId != package.OperationId)
            return new(package.OperationId, package.GameId, package.TargetServerId, MigrationStatus.Indeterminate);
        var status = StatusByAck.GetValueOrDefault(ack.Status, MigrationStatus.Indeterminate);
        return new(package.OperationId, package.GameId, package.TargetServerId, status, ack.Reason);
    }

    // NotFound alone cannot rule out a delayed request arriving after the lookup.
    public MigrationResult Reconcile(RemoteOperationLookupStatus lookup)
    {
        if (Status != MigrationStatus.Indeterminate) return this;
        if (!StatusByLookup.TryGetValue(lookup, out var next)) return this;
        return this with { Status = next, Reason = null };
    }
}

public interface IRemoteMigrationTransport
{
    Task<RemoteMigrationAck> SendMigrationAsync(GameMigrationPackage package, CancellationToken cancellationToken);
    Task<RemoteOperationLookupStatus> QueryStatusAsync(string targetServerId, string operationId, CancellationToken cancellationToken);
    Task<CommandAcceptedResponseDto> ForwardAsync(string targetServerId, RemoteCommandEnvelope envelope,
        CancellationToken cancellationToken);
}

public interface IMigrationSourceGameHost
{
    Task<GameMigrationPackage> PrepareExportAsync(string gameId, string targetServerId, string operationId,
        CancellationToken cancellationToken);
    void ResumeExportedGame(string gameId, string operationId);
    void FinalizeExportWithProxy(string gameId, string targetServerId, string operationId);
}

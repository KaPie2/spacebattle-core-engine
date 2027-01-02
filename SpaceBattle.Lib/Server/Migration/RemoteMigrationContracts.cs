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
        Guard.Reject(TargetServerId != serverId || SourceServerId == serverId,
            () => new ArgumentException("Invalid migration destination."));
        Guard.Reject(FormatVersion != ServerSnapshotReader.SupportedFormatVersion || Generation < 0,
            () => new ArgumentException("Invalid snapshot version or game generation."));
        Guard.Reject(State?.Objects is null || State.PendingCommands is { Count: > 0 },
            () => new ArgumentException("Migration requires a snapshot after draining the game."));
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
    public static MigrationResult FromAck(GameMigrationPackage package, RemoteMigrationAck? ack)
    {
        var validAck = ack is not null && ack.OperationId == package.OperationId;
        var status = validAck
            ? ack!.Status switch
            {
                RemoteAckStatus.Accepted or RemoteAckStatus.AlreadyAccepted => MigrationStatus.Completed,
                RemoteAckStatus.Rejected => MigrationStatus.Rejected,
                _ => MigrationStatus.Indeterminate
            }
            : MigrationStatus.Indeterminate;
        return new(package.OperationId, package.GameId, package.TargetServerId, status, validAck ? ack!.Reason : null);
    }

    // NotFound alone cannot rule out a delayed request arriving after the lookup.
    public MigrationResult Reconcile(RemoteOperationLookupStatus lookup) =>
        Status != MigrationStatus.Indeterminate ? this : lookup switch
        {
            RemoteOperationLookupStatus.Completed => this with { Status = MigrationStatus.Completed, Reason = null },
            RemoteOperationLookupStatus.Rejected => this with { Status = MigrationStatus.Rejected, Reason = null },
            _ => this
        };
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

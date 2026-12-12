using System.Text.Json;

namespace SpaceBattle.Lib.Server;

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

public sealed record GameMigrationPackage(
    string OperationId,
    string GameId,
    string SourceServerId,
    string TargetServerId,
    long Generation,
    JsonElement State,
    IReadOnlyList<CommandRequestDto> PendingCommands);

public sealed record RemoteMigrationAck(
    string OperationId,
    RemoteAckStatus Status,
    string? Reason = null);

public sealed record RemoteCommandEnvelope(
    string GameId,
    string Command,
    JsonElement Arguments,
    long Generation,
    string? CommandId = null);

public sealed record MigrationResult(
    string OperationId,
    string GameId,
    string TargetServerId,
    MigrationStatus Status,
    string? Reason = null,
    RemoteGameProxy? Proxy = null);

public interface IRemoteMigrationTransport
{
    Task<RemoteMigrationAck> SendMigrationAsync(GameMigrationPackage package, CancellationToken cancellationToken);
    Task<RemoteOperationLookupStatus> QueryStatusAsync(string targetServerId, string operationId, CancellationToken cancellationToken);
    bool TryForwardCommand(string targetServerId, RemoteCommandEnvelope envelope);
}

public interface IMigrationSourceGameHost
{
    GameMigrationPackage PrepareExport(string gameId, string targetServerId, string operationId);
    void ResumeExportedGame(string gameId);
    void FinalizeExportWithProxy(string gameId, string targetServerId, RemoteGameProxy proxy);
}

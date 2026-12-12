namespace SpaceBattle.Lib.Server;

/// <summary>Поэтапный строитель состояния сервера из снимка (результат не включается в интерфейс).</summary>
public interface IServerSnapshotBuilder
{
    void BeginServer(int formatVersion, long generation);
    void BeginGame(string gameId, long generation, string workerId);
    void AddObject(string objectId, int[] position, int[] velocity);
    void AddPendingCommand(CommandRequestDto command);
    void EndGame();
    void EndServer();
}

public sealed record GameObjectSnapshotDto(
    string Id,
    int[] Position,
    int[] Velocity);

public sealed record GameStateSnapshotDto(
    IReadOnlyList<GameObjectSnapshotDto> Objects,
    IReadOnlyList<CommandRequestDto>? PendingCommands = null);

public sealed record RestoredGame(
    string GameId,
    long Generation,
    string WorkerId,
    object Scope,
    IReadOnlyDictionary<string, IDictionary<string, object>> Objects,
    ScheduledGame ScheduledGame);

public sealed record RestoredServerState(
    int FormatVersion,
    long Generation,
    IReadOnlyDictionary<string, RestoredGame> Games,
    IReadOnlyDictionary<string, string> Routes);

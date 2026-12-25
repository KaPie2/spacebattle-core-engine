namespace SpaceBattle.Lib.Server;

/// <summary>Поэтапный строитель состояния сервера из снимка (результат не включается в интерфейс).</summary>
public interface IServerSnapshotBuilder
{
    void BeginServer(int formatVersion, long generation);
    void BeginGame(string gameId, long generation, string workerId);
    void AddObject(GameObjectSnapshotDto item);
    void AddPendingCommand(CommandRequestDto command);
    void EndGame();
    void EndServer();
}

public sealed record GameObjectSnapshotDto(
    string Id,
    int[] Position,
    int[] Velocity,
    int Direction = 0,
    int AngularVelocity = 0,
    int FuelLevel = 0,
    int FuelConsumption = 0)
{
    public IDictionary<string, object> ToProperties() => new Dictionary<string, object>
    {
        ["Position"] = new NVector(Position),
        ["Velocity"] = new NVector(Velocity),
        ["Angle"] = new Angle([Direction, 360]),
        ["AngleVelocity"] = new Angle([AngularVelocity, 360]),
        ["FuelLevel"] = FuelLevel,
        ["FuelConsumption"] = FuelConsumption
    };

    public static GameObjectSnapshotDto Capture(string id, IDictionary<string, object> values)
    {
        static int[] Copy(NVector vector) => Enumerable.Range(0, vector.Size).Select(i => vector[i]).ToArray();
        return new(id, Copy((NVector)values["Position"]), Copy((NVector)values["Velocity"]),
            ((Angle)values["Angle"]).Degrees, ((Angle)values["AngleVelocity"]).Degrees,
            (int)values["FuelLevel"], (int)values["FuelConsumption"]);
    }
}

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

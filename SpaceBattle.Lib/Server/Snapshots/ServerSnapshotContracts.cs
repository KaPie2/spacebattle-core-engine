using System.Text.Json.Serialization;

namespace SpaceBattle.Lib.Server;

/// <summary>РџРѕСЌС‚Р°РїРЅС‹Р№ СЃС‚СЂРѕРёС‚РµР»СЊ СЃРѕСЃС‚РѕСЏРЅРёСЏ СЃРµСЂРІРµСЂР° РёР· СЃРЅРёРјРєР° (СЂРµР·СѓР»СЊС‚Р°С‚ РЅРµ РІРєР»СЋС‡Р°РµС‚СЃСЏ РІ РёРЅС‚РµСЂС„РµР№СЃ).</summary>
public interface IServerSnapshotBuilder
{
    void BeginServer(int formatVersion, long generation);
    void BeginGame(string gameId, long generation, string workerId);
    void AddObject(GameObjectSnapshotDto item);
    void AddPendingCommand(CommandRequestDto command);
    void EndGame();
    void EndServer();
}

/// <summary>Р”РѕРїРѕР»РЅРёС‚РµР»СЊРЅРѕРµ СЂР°СЃС€РёСЂРµРЅРёРµ СЃС‚СЂРѕРёС‚РµР»СЏ РґР»СЏ РїРµСЂРµРґР°С‡Рё РїСЂР°РІРёР» РјРёСЂР° Рё JSON-РѕРїСЂРµРґРµР»РµРЅРёР№ РєРѕРјР°РЅРґ РёРіСЂС‹.</summary>
public interface IServerGamePolicyBuilder : IServerSnapshotBuilder
{
    void ConfigureGamePolicy(
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands);
}

public sealed record GameObjectSnapshotDto(
    string Id,
    int[] Position,
    int[] Velocity,
    int Direction = 0,
    int AngularVelocity = 0,
    int FuelLevel = 0,
    int FuelConsumption = 0,
    int AngleDenominator = 360,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Health = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxHealth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Speed = null)
{
    public IDictionary<string, object> ToProperties()
    {
        var velocity = new NVector(Velocity);
        return new Dictionary<string, object>
        {
            ["Position"] = new NVector(Position),
            ["Velocity"] = velocity,
            ["Speed"] = Speed ?? ShipHeadingMath.Magnitude(velocity),
            ["Angle"] = new Angle([Direction, AngleDenominator]),
            ["AngleVelocity"] = new Angle([AngularVelocity, AngleDenominator]),
            ["FuelLevel"] = FuelLevel,
            ["FuelConsumption"] = FuelConsumption,
            ["Health"] = Health ?? MaxHealth ?? Ship.DefaultHealth,
            ["MaxHealth"] = MaxHealth ?? Ship.DefaultHealth
        };
    }

    public static GameObjectSnapshotDto Capture(string id, IDictionary<string, object> values)
    {
        static int[] Copy(NVector vector) => Enumerable.Range(0, vector.Size).Select(i => vector[i]).ToArray();
        var direction = (Angle)values["Angle"];
        var rotation = (Angle)values["AngleVelocity"];
        Guard.Require(direction.Denominator > 0 && direction.Denominator == rotation.Denominator,
            () => new InvalidOperationException("Direction and angular velocity require the same positive denominator."));
        var health = values.TryGetValue("Health", out var rawHealth) ? (int)rawHealth : Ship.DefaultHealth;
        var maxHealth = values.TryGetValue("MaxHealth", out var rawMax) ? (int)rawMax : Ship.DefaultHealth;
        var hasCustomHealth = health != Ship.DefaultHealth || maxHealth != Ship.DefaultHealth;
        var velocity = (NVector)values["Velocity"];
        return new(id, Copy((NVector)values["Position"]), Copy(velocity),
            direction.Degrees, rotation.SignedSteps,
            (int)values["FuelLevel"], (int)values["FuelConsumption"], direction.Denominator,
            hasCustomHealth ? health : null,
            hasCustomHealth ? maxHealth : null,
            values.TryGetValue("Speed", out var speed) ? ShipHeadingMath.SpeedForSnapshot(velocity, (double)speed) : null);
    }
}

public sealed record GameOutcomeDto(
    string Status,
    string? WinnerId,
    string? LoserId,
    string Reason,
    DateTimeOffset FinishedAt);

public sealed record GameSessionSnapshotDto(
    GameModeSnapshotDto Mode,
    GameOutcomeDto? Outcome,
    IReadOnlyList<GameObjectSnapshotDto> InitialObjects);

public interface IGameSessionSnapshotBuilder : IServerGamePolicyBuilder
{
    void ConfigureSession(GameSessionSnapshotDto session);
}

public sealed record GameStateSnapshotDto(
    IReadOnlyList<GameObjectSnapshotDto> Objects,
    IReadOnlyList<CommandRequestDto>? PendingCommands = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GameRulesSnapshotDto? Rules = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, CommandDefinitionDto>? Commands = null);

public sealed record RestoredGame(
    string GameId,
    long Generation,
    string WorkerId,
    object Scope,
    IReadOnlyDictionary<string, IDictionary<string, object>> Objects,
    ScheduledGame ScheduledGame,
    GameRulesSnapshotDto? Rules = null,
    IReadOnlyDictionary<string, CommandDefinitionDto>? Commands = null,
    GameSessionSnapshotDto? Session = null);

public sealed record RestoredServerState(
    int FormatVersion,
    long Generation,
    IReadOnlyDictionary<string, RestoredGame> Games,
    IReadOnlyDictionary<string, string> Routes);

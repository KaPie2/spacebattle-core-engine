using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class GameServerOptions
{
    public bool FollowHeading { get; set; }
    internal bool AllowEmptyGames { get; set; }
    internal object GameGate { get; } = new();
    public string ServerId { get; set; } = "server-1";
    public string? RestoreSnapshotPath { get; set; }
    public string? SaveSnapshotPath { get; set; }
    public int WorkerCount { get; set; } = 2;
    public int ExecutorsPerWorker { get; set; } = 1;
    public int QueueCapacity { get; set; } = 128;
    public int LateCommandCapacity { get; set; } = GameServerRuntime.DefaultLateCommandCapacity;
    public int QuantumMilliseconds { get; set; } = 10;
    public int MaxResultConnections { get; set; } = 64;
    public int ResultCapacity { get; set; } = 128;
    public int ResultSendTimeoutMilliseconds { get; set; } = 5000;
    public List<GameOptions> Games { get; set; } = [];

    public void Validate()
    {
        if (LateCommandCapacity <= 0) throw new ArgumentException("LateCommandCapacity must be positive.");

        ArgumentException.ThrowIfNullOrWhiteSpace(ServerId);
        if (WorkerCount <= 0 || ExecutorsPerWorker <= 0 || QueueCapacity <= 0 || QuantumMilliseconds <= 0)
            throw new ArgumentException("WorkerCount, ExecutorsPerWorker, QueueCapacity and QuantumMilliseconds must be positive.");
        if (MaxResultConnections <= 0 || ResultCapacity <= 0 || ResultSendTimeoutMilliseconds <= 0)
            throw new ArgumentException("Result connection, capacity and timeout limits must be positive.");
        if (Games is null || (!AllowEmptyGames && Games.Count == 0) || Games.Any(game => game is null ||
            string.IsNullOrWhiteSpace(game.Id) || game.Generation < 0) ||
            Games.Select(game => game.Id).Distinct(StringComparer.Ordinal).Count() != Games.Count)
            throw new ArgumentException("Configure games with unique IDs and non-negative generations.");
        foreach (var game in Games)
        {
            if (game.Objects is null || game.Objects.Any(item => item is null ||
                string.IsNullOrWhiteSpace(item.Id) || item.Position is null || item.Velocity is null ||
                item.Position.Length == 0 || item.Position.Length != item.Velocity.Length ||
                (item.Direction is not null && (item.Direction.Length < 2 || item.Direction[1] <= 0)) ||
                (item.AngleVelocity is not null && (item.AngleVelocity.Length < 2 || item.AngleVelocity[1] != (item.Direction?[1] ?? 360))) ||
                item.FuelLevel < 0 || item.FuelConsumption < 0) ||
                game.Objects.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != game.Objects.Count)
                throw new ArgumentException($"Game '{game.Id}' needs unique objects with valid vectors, angles and fuel.");
        }
    }
}

public sealed class GameOptions
{
    public string Id { get; set; } = "";
    public long Generation { get; set; }
    public List<MovingObjectOptions> Objects { get; set; } = [];
}

public sealed class MovingObjectOptions
{
    public string Id { get; set; } = "";
    public int[] Position { get; set; } = [];
    public int[] Velocity { get; set; } = [];
    public int[]? Direction { get; set; }
    public int[]? AngleVelocity { get; set; }
    public int? FuelLevel { get; set; }
    public int? FuelConsumption { get; set; }
}

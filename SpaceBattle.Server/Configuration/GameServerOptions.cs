using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class GameServerOptions
{
    public bool FollowHeading { get; set; }
    public string? RulesPath { get; set; }
    public string? CommandsPath { get; set; }
    public Dictionary<string, CommandDefinitionOptions> Commands { get; set; } = new(StringComparer.Ordinal);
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

    public GameRulesSnapshotDto LoadRules() =>
        LoadConfiguredRules() ?? new GameRulesSnapshotDto(BurnFuel: true, FollowHeading: FollowHeading);

    public GameRulesSnapshotDto? LoadConfiguredRules() =>
        string.IsNullOrWhiteSpace(RulesPath)
            ? (FollowHeading ? new GameRulesSnapshotDto(BurnFuel: true, FollowHeading: true) : null)
            : GameRulesTxtParser.Parse(File.ReadAllText(ResolveExistingPath(RulesPath, "Rules")));

    public IReadOnlyDictionary<string, CommandDefinitionDto> LoadCommands() =>
        LoadConfiguredCommands() ?? GameRulePolicyCatalog.DefaultCommands();

    public IReadOnlyDictionary<string, CommandDefinitionDto>? LoadConfiguredCommands() =>
        !string.IsNullOrWhiteSpace(CommandsPath)
            ? ConvertCommands(LoadCommandsFile(File.ReadAllText(ResolveExistingPath(CommandsPath, "Commands"))))
            : Commands is { Count: > 0 }
                ? ConvertCommands(Commands)
                : null;

    private static string ResolveExistingPath(string configuredPath, string label)
    {
        var baseCandidate = !Path.IsPathRooted(configuredPath)
            ? Path.Combine(AppContext.BaseDirectory, configuredPath)
            : configuredPath;
        return File.Exists(configuredPath)
            ? Path.GetFullPath(configuredPath)
            : File.Exists(baseCandidate)
                ? baseCandidate
                : throw new FileNotFoundException($"{label} file '{configuredPath}' was not found.", configuredPath);
    }

    private static Dictionary<string, CommandDefinitionOptions> LoadCommandsFile(string json)
    {
        using var document = JsonDocument.Parse(json);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        JsonElement nested = default;
        var hasNested = document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("Commands", out nested);
        return hasNested
            ? (nested.Deserialize<Dictionary<string, CommandDefinitionOptions>>(options)
                ?? throw new ArgumentException("Commands JSON section is invalid."))
            : (JsonSerializer.Deserialize<Dictionary<string, CommandDefinitionOptions>>(json, options)
                ?? throw new ArgumentException("Commands JSON is invalid."));
    }

    private static IReadOnlyDictionary<string, CommandDefinitionDto> ConvertCommands(
        IReadOnlyDictionary<string, CommandDefinitionOptions> raw)
    {
        var converted = new Dictionary<string, CommandDefinitionDto>(StringComparer.Ordinal);
        foreach (var (name, def) in raw)
        {
            Guard.Require(def is not null, () => new ArgumentException($"Command '{name}' definition cannot be null."));

            var args = def!.Arguments?.ToDictionary(
                pair => pair.Key,
                pair => new CommandArgumentSpecDto(
                    pair.Value.Type,
                    pair.Value.Required,
                    pair.Value.Min,
                    pair.Value.Max,
                    pair.Value.Length,
                    pair.Value.Default),
                StringComparer.Ordinal);

            converted[name] = new CommandDefinitionDto(def.Steps ?? [], args);
        }

        return converted;
    }

    public void Validate()
    {
        Guard.Reject(LateCommandCapacity <= 0, () => new ArgumentException("LateCommandCapacity must be positive."));

        ArgumentException.ThrowIfNullOrWhiteSpace(ServerId);
        Guard.Reject(WorkerCount <= 0 || ExecutorsPerWorker <= 0 || QueueCapacity <= 0 || QuantumMilliseconds <= 0,
            () => new ArgumentException("WorkerCount, ExecutorsPerWorker, QueueCapacity and QuantumMilliseconds must be positive."));
        Guard.Reject(MaxResultConnections <= 0 || ResultCapacity <= 0 || ResultSendTimeoutMilliseconds <= 0,
            () => new ArgumentException("Result connection, capacity and timeout limits must be positive."));
        Guard.Reject(Games is null || (!AllowEmptyGames && Games.Count == 0) || Games.Any(game => game is null ||
            string.IsNullOrWhiteSpace(game.Id) || game.Generation < 0) ||
            Games.Select(game => game.Id).Distinct(StringComparer.Ordinal).Count() != Games.Count,
            () => new ArgumentException("Configure games with unique IDs and non-negative generations."));
        foreach (var game in Games!)
        {
            Guard.Reject(game.Objects is null || game.Objects.Any(item => item is null ||
                string.IsNullOrWhiteSpace(item.Id) || item.Position is null || item.Velocity is null ||
                (item.Speed is { } speed && (!double.IsFinite(speed) || speed < 0)) ||
                item.Position.Length == 0 || item.Position.Length != item.Velocity.Length ||
                (item.Direction is not null && (item.Direction.Length != 2 || item.Direction[1] <= 0)) ||
                (item.AngleVelocity is not null && (item.AngleVelocity.Length != 2 || item.AngleVelocity[1] != (item.Direction?[1] ?? 360))) ||
                item.FuelLevel < 0 || item.FuelConsumption < 0 ||
                item.MaxHealth is <= 0 || item.Health is < 0 ||
                (item.Health is { } h && h > (item.MaxHealth ?? Ship.DefaultHealth))) ||
                game.Objects.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != game.Objects.Count,
                () => new ArgumentException($"Game '{game.Id}' needs unique objects with valid vectors, angles and fuel."));
        }

        var rules = LoadRules();
        var commands = LoadCommands();
        var errors = new List<string>();
        GameRulePolicyCatalog.Validate(rules, commands, errors);
        Guard.Require(errors.Count == 0, () => new ArgumentException(string.Join(" ", errors)));
    }
}

public sealed class CommandDefinitionOptions
{
    public string[] Steps { get; set; } = [];
    public Dictionary<string, CommandArgumentOptions>? Arguments { get; set; }
}

public sealed class CommandArgumentOptions
{
    public string Type { get; set; } = "string";
    public bool Required { get; set; }
    public int? Min { get; set; }
    public int? Max { get; set; }
    public int? Length { get; set; }
    public int? Default { get; set; }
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
    public double? Speed { get; set; }
    public int[]? Direction { get; set; }
    public int[]? AngleVelocity { get; set; }
    public int? FuelLevel { get; set; }
    public int? FuelConsumption { get; set; }
    public int? Health { get; set; }
    public int? MaxHealth { get; set; }
}

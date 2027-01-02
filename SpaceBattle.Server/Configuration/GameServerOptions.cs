using System.Text.Json;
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

    public GameRulesSnapshotDto? LoadConfiguredRules()
    {
        if (string.IsNullOrWhiteSpace(RulesPath))
            return FollowHeading ? new GameRulesSnapshotDto(BurnFuel: true, FollowHeading: true) : null;

        var path = ResolveExistingPath(RulesPath, "Rules");
        return GameRulesTxtParser.Parse(File.ReadAllText(path));
    }

    public IReadOnlyDictionary<string, CommandDefinitionDto> LoadCommands() =>
        LoadConfiguredCommands() ?? GameRulePolicyCatalog.DefaultCommands();

    public IReadOnlyDictionary<string, CommandDefinitionDto>? LoadConfiguredCommands()
    {
        if (!string.IsNullOrWhiteSpace(CommandsPath))
        {
            var path = ResolveExistingPath(CommandsPath, "Commands");
            var raw = LoadCommandsFile(File.ReadAllText(path));
            return ConvertCommands(raw);
        }

        if (Commands is { Count: > 0 })
            return ConvertCommands(Commands);

        return null;
    }

    private static string ResolveExistingPath(string configuredPath, string label)
    {
        if (File.Exists(configuredPath))
            return Path.GetFullPath(configuredPath);

        if (!Path.IsPathRooted(configuredPath))
        {
            var baseCandidate = Path.Combine(AppContext.BaseDirectory, configuredPath);
            if (File.Exists(baseCandidate))
                return baseCandidate;
        }

        throw new FileNotFoundException($"{label} file '{configuredPath}' was not found.", configuredPath);
    }

    private static Dictionary<string, CommandDefinitionOptions> LoadCommandsFile(string json)
    {
        using var document = JsonDocument.Parse(json);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("Commands", out var nested))
        {
            return nested.Deserialize<Dictionary<string, CommandDefinitionOptions>>(options)
                ?? throw new ArgumentException("Commands JSON section is invalid.");
        }

        return JsonSerializer.Deserialize<Dictionary<string, CommandDefinitionOptions>>(json, options)
            ?? throw new ArgumentException("Commands JSON is invalid.");
    }

    private static IReadOnlyDictionary<string, CommandDefinitionDto> ConvertCommands(
        IReadOnlyDictionary<string, CommandDefinitionOptions> raw)
    {
        var converted = new Dictionary<string, CommandDefinitionDto>(StringComparer.Ordinal);
        foreach (var (name, def) in raw)
        {
            if (def is null)
                throw new ArgumentException($"Command '{name}' definition cannot be null.");

            var args = def.Arguments?.ToDictionary(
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
                (item.Speed is { } speed && (!double.IsFinite(speed) || speed < 0)) ||
                item.Position.Length == 0 || item.Position.Length != item.Velocity.Length ||
                (item.Direction is not null && (item.Direction.Length != 2 || item.Direction[1] <= 0)) ||
                (item.AngleVelocity is not null && (item.AngleVelocity.Length != 2 || item.AngleVelocity[1] != (item.Direction?[1] ?? 360))) ||
                item.FuelLevel < 0 || item.FuelConsumption < 0 ||
                item.MaxHealth is <= 0 || item.Health is < 0 ||
                (item.Health is { } h && h > (item.MaxHealth ?? SpaceBattle.Lib.Ship.DefaultHealth))) ||
                game.Objects.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != game.Objects.Count)
                throw new ArgumentException($"Game '{game.Id}' needs unique objects with valid vectors, angles and fuel.");
        }

        var rules = LoadRules();
        var commands = LoadCommands();
        var errors = new List<string>();
        GameRulePolicyCatalog.Validate(rules, commands, errors);
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(" ", errors));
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

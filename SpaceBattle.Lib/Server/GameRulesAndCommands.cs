using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpaceBattle.Lib.Server;

public sealed record GameBoundsDto(int MinX, int MaxX, int MinY, int MaxY);

public sealed record GameRulesSnapshotDto(
    bool BurnFuel = true,
    bool FollowHeading = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GameBoundsDto? FieldBounds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxStep = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? AllowedCommands = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CheckCollisions = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CollisionDamage = null);

public sealed record CommandArgumentSpecDto(
    string Type = "string",
    bool Required = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Min = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Max = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Length = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Default = null);

public sealed record CommandDefinitionDto(
    IReadOnlyList<string> Steps,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, CommandArgumentSpecDto>? Arguments = null);

public static class GameRulesTxtParser
{
    private sealed class RuleDraft
    {
        public bool BurnFuel { get; set; } = true;
        public bool FollowHeading { get; set; }
        public GameBoundsDto? FieldBounds { get; set; }
        public int? MaxStep { get; set; }
        public IReadOnlyList<string>? AllowedCommands { get; set; }
        public bool CheckCollisions { get; set; }
    }

    private static readonly IReadOnlyDictionary<string, Action<RuleDraft, string, int>> KeyHandlers =
        new Dictionary<string, Action<RuleDraft, string, int>>(StringComparer.OrdinalIgnoreCase)
        {
            ["burn_fuel"] = (draft, value, line) => draft.BurnFuel = ParseBool(value, "burn_fuel", line),
            ["follow_heading"] = (draft, value, line) => draft.FollowHeading = ParseBool(value, "follow_heading", line),
            ["field_bounds"] = (draft, value, line) => draft.FieldBounds = ParseBounds(value, line),
            ["max_step"] = (draft, value, line) => draft.MaxStep = ParsePositiveInt(value, "max_step", line),
            ["allowed_commands"] = (draft, value, line) => draft.AllowedCommands = ParseCommands(value, line),
            ["check_collisions"] = (draft, value, line) => draft.CheckCollisions = ParseBool(value, "check_collisions", line)
        };

    public static GameRulesSnapshotDto Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var draft = new RuleDraft();
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        foreach (var (trimmed, lineNumber) in lines
            .Select((raw, index) => (Trimmed: raw.Trim(), LineNumber: index + 1))
            .Where(entry => entry.Trimmed.Length > 0 && !entry.Trimmed.StartsWith('#') && !entry.Trimmed.StartsWith(';')))
        {
            var separator = trimmed.IndexOf('=');
            Guard.Require(separator > 0, () => new FormatException($"Invalid rule syntax on line {lineNumber}: expected 'key = value'."));

            var key = trimmed[..separator].Trim();
            var value = StripInlineComment(trimmed[(separator + 1)..]).Trim();
            var apply = KeyHandlers.GetValueOrDefault(key);
            Guard.Require(apply is not null, () => new FormatException($"Unknown rule key '{key}' on line {lineNumber}."));

            apply!(draft, value, lineNumber);
        }

        return new GameRulesSnapshotDto(
            draft.BurnFuel,
            draft.FollowHeading,
            draft.FieldBounds,
            draft.MaxStep,
            draft.AllowedCommands,
            draft.CheckCollisions);
    }

    private static string StripInlineComment(string raw)
    {
        var hash = raw.IndexOf('#');
        return hash >= 0 ? raw[..hash] : raw;
    }

    private static bool ParseBool(string value, string key, int line) =>
        bool.TryParse(value, out var parsed)
            ? parsed
            : throw new FormatException($"Rule '{key}' on line {line} expects true or false.");

    private static int ParsePositiveInt(string value, string key, int line) =>
        int.TryParse(value, out var parsed) && parsed > 0
            ? parsed
            : throw new FormatException($"Rule '{key}' on line {line} expects a positive integer.");

    private static GameBoundsDto ParseBounds(string value, int line)
    {
        var parts = value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parsed = parts.Length == 4
            && int.TryParse(parts[0], out var minX) && int.TryParse(parts[1], out var maxX)
            && int.TryParse(parts[2], out var minY) && int.TryParse(parts[3], out var maxY)
            && minX <= maxX && minY <= maxY
            ? new GameBoundsDto(minX, maxX, minY, maxY)
            : null;
        return parsed ?? throw new FormatException($"Rule 'field_bounds' on line {line} expects 'minX, maxX, minY, maxY' with min <= max.");
    }

    private static IReadOnlyList<string>? ParseCommands(string value, int line)
    {
        return Guard.Match(
            string.IsNullOrWhiteSpace(value) || value == "*",
            () => (IReadOnlyList<string>?)null,
            () =>
            {
                var items = value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                Guard.Require(items.Length > 0, () => new FormatException($"Rule 'allowed_commands' on line {line} cannot be empty."));
                return items;
            });
    }
}

public static class GameRulePolicyCatalog
{
    private static readonly IReadOnlyList<(Func<GameRulesSnapshotDto, IReadOnlyDictionary<string, CommandDefinitionDto>?, bool> Failed, string Message)> RuleChecks =
    [
        ((rules, _) => rules.FieldBounds is { } bounds && (bounds.MinX > bounds.MaxX || bounds.MinY > bounds.MaxY),
            "Game rules FieldBounds requires MinX <= MaxX and MinY <= MaxY."),
        ((rules, _) => rules.MaxStep is <= 0 or > GameRulesDsl.MaxStepLimit,
            $"Game rules MaxStep must be between 1 and {GameRulesDsl.MaxStepLimit}."),
        ((rules, _) => rules.CollisionDamage is not null && !rules.CheckCollisions,
            "Game rules CollisionDamage requires CheckCollisions to be enabled."),
        ((rules, _) => rules.CollisionDamage is { } dmg && (dmg < GameRulesDsl.MinCollisionDamage || dmg > GameRulesDsl.MaxCollisionDamage),
            $"Game rules CollisionDamage must be between {GameRulesDsl.MinCollisionDamage} and {GameRulesDsl.MaxCollisionDamage}."),
        ((rules, _) => rules.AllowedCommands is { Count: > 0 } allowed && allowed.Any(string.IsNullOrWhiteSpace),
            "Game rules AllowedCommands cannot contain blank command names."),
        ((rules, commands) => rules.AllowedCommands is { Count: > 0 } allowed && commands is not null && allowed.Any(name => name != "*" && !commands.ContainsKey(name)),
            "Game rules AllowedCommands references an undefined command.")
    ];

    public static IReadOnlySet<string> SupportedSteps { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Ship.Move",
        "Ship.Rotate",
        "Ship.TurnLeft",
        "Ship.TurnRight",
        "Ship.Boost",
        "Ship.Brake",
        "Ship.Refuel",
        "Ship.AlignVelocity",
        "Ship.CheckCollisions",
        "Ship.Fire"
    };

    public static IReadOnlySet<string> SupportedArgumentTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "objectId",
        "string",
        "int",
        "int[]"
    };

    public static IReadOnlyDictionary<string, CommandDefinitionDto> DefaultCommands()
    {
        var objectIdOnly = new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal)
        {
            ["objectId"] = new("objectId", Required: true)
        };
        return new Dictionary<string, CommandDefinitionDto>(StringComparer.Ordinal)
        {
            ["Move"] = new(["Ship.Move"], objectIdOnly),
            ["Rotate"] = new(["Ship.Rotate"], objectIdOnly)
        };
    }

    public static void Validate(
        GameRulesSnapshotDto? rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? commands,
        ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        Guard.When(rules is not null, () =>
        {
            foreach (var (_, message) in RuleChecks.Where(check => check.Failed(rules!, commands)))
                errors.Add(message);
        });
        Guard.When(commands is not null, () => ValidateCommands(commands!, errors));
    }

    private static void ValidateCommands(IReadOnlyDictionary<string, CommandDefinitionDto> commands, ICollection<string> errors)
    {
        Guard.When(commands.Count == 0, () => errors.Add("Game Commands catalog cannot be empty when specified."));

        foreach (var (name, def) in commands)
        {
            var emptyName = string.IsNullOrWhiteSpace(name);
            Guard.When(emptyName, () => errors.Add("Command name cannot be empty."));
            Guard.When(!emptyName, () => ValidateCommandDefinition(name, def, errors));
        }
    }

    private static void ValidateCommandDefinition(string name, CommandDefinitionDto? def, ICollection<string> errors)
    {
        var invalidSteps = def is null || def.Steps is null || def.Steps.Count == 0 ||
            def.Steps.Any(step => string.IsNullOrWhiteSpace(step) || !SupportedSteps.Contains(step));
        Guard.When(invalidSteps, () => errors.Add($"Command '{name}' must reference only supported IoC steps."));

        foreach (var (argName, spec) in def?.Arguments ?? Enumerable.Empty<KeyValuePair<string, CommandArgumentSpecDto>>())
            ValidateArgumentSpec(name, argName, spec, errors);
    }

    private static void ValidateArgumentSpec(string commandName, string argName, CommandArgumentSpecDto? spec, ICollection<string> errors)
    {
        var invalidHeader = string.IsNullOrWhiteSpace(argName) || spec is null || !SupportedArgumentTypes.Contains(spec.Type);
        Guard.When(invalidHeader, () => errors.Add($"Command '{commandName}' has invalid argument spec '{argName}'."));
        Guard.When(!invalidHeader, () =>
        {
            Guard.When(spec!.Min is not null && spec.Max is not null && spec.Min > spec.Max,
                () => errors.Add($"Command '{commandName}' argument '{argName}' has Min > Max."));
            Guard.When(spec.Length is <= 0,
                () => errors.Add($"Command '{commandName}' argument '{argName}' Length must be positive."));
            Guard.When(spec.Default is { } defVal && ((spec.Min is { } min && defVal < min) || (spec.Max is { } max && defVal > max)),
                () => errors.Add($"Command '{commandName}' argument '{argName}' Default is out of range."));
        });
    }

    public static IReadOnlyDictionary<string, CommandDefinitionDto> ResolveEffectiveCommands(
        GameRulesSnapshotDto rules,
        IReadOnlyDictionary<string, CommandDefinitionDto> definedCommands)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(definedCommands);

        var unrestricted = rules.AllowedCommands is null || rules.AllowedCommands.Count == 0 || rules.AllowedCommands.Contains("*");
        return Guard.Match(
            unrestricted,
            () => new Dictionary<string, CommandDefinitionDto>(definedCommands, StringComparer.Ordinal),
            () => rules.AllowedCommands!.Distinct(StringComparer.Ordinal).ToDictionary(
                commandName => commandName,
                commandName => definedCommands.TryGetValue(commandName, out var definition)
                    ? definition
                    : throw new ArgumentException($"Allowed command '{commandName}' is not defined in Commands JSON."),
                StringComparer.Ordinal));
    }
}

public static class CommandArgumentBinder
{
    private static readonly IReadOnlyDictionary<string, Func<JsonElement, CommandArgumentSpecDto, IReadOnlySet<string>, object>> Handlers =
        new Dictionary<string, Func<JsonElement, CommandArgumentSpecDto, IReadOnlySet<string>, object>>(StringComparer.Ordinal)
        {
            ["objectId"] = ParseObjectId,
            ["string"] = ParseString,
            ["int"] = ParseInt,
            ["int[]"] = ParseIntArray
        };

    public static (string ObjectId, IReadOnlyDictionary<string, object> Arguments) Bind(
        CommandDefinitionDto definition,
        JsonElement rawArguments,
        IReadOnlySet<string> knownObjectIds)
    {
        Guard.Require(rawArguments.ValueKind == JsonValueKind.Object,
            () => new InvalidOperationException(SubmissionReasons.InvalidArguments));

        var specs = definition.Arguments ?? new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal);
        var bound = new Dictionary<string, object>(StringComparer.Ordinal);

        foreach (var prop in rawArguments.EnumerateObject())
        {
            var spec = specs.GetValueOrDefault(prop.Name);
            var parse = spec is null ? null : Handlers.GetValueOrDefault(spec.Type);
            Guard.Require(spec is not null && parse is not null,
                () => new InvalidOperationException(SubmissionReasons.InvalidArguments));

            bound[prop.Name] = parse!(prop.Value, spec!, knownObjectIds);
        }

        foreach (var (name, spec) in specs.Where(pair => !bound.ContainsKey(pair.Key)))
        {
            Guard.Reject(spec.Required, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
            Guard.When(spec.Default is not null, () => bound[name] = spec.Default!);
        }

        var hasObjectId = bound.TryGetValue("objectId", out var idValue) && idValue is string id && knownObjectIds.Contains(id);
        Guard.Require(hasObjectId, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));

        return ((string)bound["objectId"], bound);
    }

    private static object ParseObjectId(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> knownIds)
    {
        var id = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        Guard.Require(id is not null && knownIds.Contains(id), () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        return id!;
    }

    private static object ParseString(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> _)
    {
        var text = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        Guard.Reject(string.IsNullOrWhiteSpace(text), () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        return text!;
    }

    private static object ParseInt(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> _)
    {
        int number = 0;
        var parsed = element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out number);
        Guard.Require(parsed, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        Guard.Reject((spec.Min is { } min && number < min) || (spec.Max is { } max && number > max),
            () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        return number;
    }

    private static object ParseIntArray(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> _)
    {
        Guard.Require(element.ValueKind == JsonValueKind.Array, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        var values = element.EnumerateArray()
            .Select(item => (int)ParseInt(item, spec, null!))
            .ToArray();
        Guard.Reject(spec.Length is { } len && values.Length != len, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        return values;
    }
}

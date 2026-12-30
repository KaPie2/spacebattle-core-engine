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

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
                continue;

            var separator = trimmed.IndexOf('=');
            if (separator <= 0)
                throw new FormatException($"Invalid rule syntax on line {i + 1}: expected 'key = value'.");

            var key = trimmed[..separator].Trim();
            var value = StripInlineComment(trimmed[(separator + 1)..]).Trim();
            if (!KeyHandlers.TryGetValue(key, out var apply))
                throw new FormatException($"Unknown rule key '{key}' on line {i + 1}.");

            apply(draft, value, i + 1);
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
        if (parts.Length != 4 ||
            !int.TryParse(parts[0], out var minX) || !int.TryParse(parts[1], out var maxX) ||
            !int.TryParse(parts[2], out var minY) || !int.TryParse(parts[3], out var maxY) ||
            minX > maxX || minY > maxY)
        {
            throw new FormatException($"Rule 'field_bounds' on line {line} expects 'minX, maxX, minY, maxY' with min <= max.");
        }

        return new GameBoundsDto(minX, maxX, minY, maxY);
    }

    private static IReadOnlyList<string>? ParseCommands(string value, int line)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "*")
            return null;

        var items = value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (items.Length == 0)
            throw new FormatException($"Rule 'allowed_commands' on line {line} cannot be empty.");

        return items;
    }
}

public static class GameRulePolicyCatalog
{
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

        if (rules is not null)
        {
            if (rules.FieldBounds is { } bounds && (bounds.MinX > bounds.MaxX || bounds.MinY > bounds.MaxY))
                errors.Add("Game rules FieldBounds requires MinX <= MaxX and MinY <= MaxY.");

            if (rules.MaxStep is <= 0 or > GameRulesDsl.MaxStepLimit)
                errors.Add($"Game rules MaxStep must be between 1 and {GameRulesDsl.MaxStepLimit}.");

            if (rules.CollisionDamage is { } dmg)
            {
                if (!rules.CheckCollisions)
                    errors.Add("Game rules CollisionDamage requires CheckCollisions to be enabled.");
                if (dmg < GameRulesDsl.MinCollisionDamage || dmg > GameRulesDsl.MaxCollisionDamage)
                    errors.Add($"Game rules CollisionDamage must be between {GameRulesDsl.MinCollisionDamage} and {GameRulesDsl.MaxCollisionDamage}.");
            }

            if (rules.AllowedCommands is { Count: > 0 } allowed)
            {
                if (allowed.Any(string.IsNullOrWhiteSpace))
                    errors.Add("Game rules AllowedCommands cannot contain blank command names.");

                if (commands is not null && allowed.Any(name => name != "*" && !commands.ContainsKey(name)))
                    errors.Add("Game rules AllowedCommands references an undefined command.");
            }
        }

        if (commands is null) return;

        if (commands.Count == 0)
            errors.Add("Game Commands catalog cannot be empty when specified.");

        foreach (var (name, def) in commands)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add("Command name cannot be empty.");
                continue;
            }

            if (def is null || def.Steps is null || def.Steps.Count == 0 ||
                def.Steps.Any(step => string.IsNullOrWhiteSpace(step) || !SupportedSteps.Contains(step)))
            {
                errors.Add($"Command '{name}' must reference only supported IoC steps.");
            }

            if (def?.Arguments is null) continue;

            foreach (var (argName, spec) in def.Arguments)
            {
                if (string.IsNullOrWhiteSpace(argName) || spec is null || !SupportedArgumentTypes.Contains(spec.Type))
                {
                    errors.Add($"Command '{name}' has invalid argument spec '{argName}'.");
                    continue;
                }

                if (spec.Min is not null && spec.Max is not null && spec.Min > spec.Max)
                    errors.Add($"Command '{name}' argument '{argName}' has Min > Max.");

                if (spec.Length is <= 0)
                    errors.Add($"Command '{name}' argument '{argName}' Length must be positive.");

                if (spec.Default is { } defVal && ((spec.Min is { } min && defVal < min) || (spec.Max is { } max && defVal > max)))
                    errors.Add($"Command '{name}' argument '{argName}' Default is out of range.");
            }
        }
    }

    public static IReadOnlyDictionary<string, CommandDefinitionDto> ResolveEffectiveCommands(
        GameRulesSnapshotDto rules,
        IReadOnlyDictionary<string, CommandDefinitionDto> definedCommands)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(definedCommands);

        if (rules.AllowedCommands is null || rules.AllowedCommands.Count == 0 || rules.AllowedCommands.Contains("*"))
            return new Dictionary<string, CommandDefinitionDto>(definedCommands, StringComparer.Ordinal);

        var filtered = new Dictionary<string, CommandDefinitionDto>(StringComparer.Ordinal);
        foreach (var commandName in rules.AllowedCommands)
        {
            if (!definedCommands.TryGetValue(commandName, out var definition))
                throw new ArgumentException($"Allowed command '{commandName}' is not defined in Commands JSON.");

            filtered[commandName] = definition;
        }

        return filtered;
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
        if (rawArguments.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        var specs = definition.Arguments ?? new Dictionary<string, CommandArgumentSpecDto>(StringComparer.Ordinal);
        var bound = new Dictionary<string, object>(StringComparer.Ordinal);

        foreach (var prop in rawArguments.EnumerateObject())
        {
            if (!specs.TryGetValue(prop.Name, out var spec) || !Handlers.TryGetValue(spec.Type, out var parse))
                throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

            bound[prop.Name] = parse(prop.Value, spec, knownObjectIds);
        }

        foreach (var (name, spec) in specs)
        {
            if (bound.ContainsKey(name)) continue;

            if (spec.Required)
                throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

            if (spec.Default is { } fallback)
                bound[name] = fallback;
        }

        if (!bound.TryGetValue("objectId", out var idValue) || idValue is not string objectId ||
            !knownObjectIds.Contains(objectId))
        {
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);
        }

        return (objectId, bound);
    }

    private static object ParseObjectId(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> knownIds)
    {
        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } id || !knownIds.Contains(id))
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        return id;
    }

    private static object ParseString(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> _)
    {
        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } text || string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        return text;
    }

    private static object ParseInt(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> _)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var number))
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        if ((spec.Min is { } min && number < min) || (spec.Max is { } max && number > max))
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        return number;
    }

    private static object ParseIntArray(JsonElement element, CommandArgumentSpecDto spec, IReadOnlySet<string> _)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        var values = new List<int>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var number))
                throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

            if ((spec.Min is { } min && number < min) || (spec.Max is { } max && number > max))
                throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

            values.Add(number);
        }

        if (spec.Length is { } len && values.Count != len)
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        return values.ToArray();
    }
}

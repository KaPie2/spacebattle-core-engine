using System.Text;

namespace SpaceBattle.Lib.Server;

public sealed record DslValidationErrorDto(int Line, string Message);

public sealed record DslValidationResultDto(
    bool Valid,
    IReadOnlyList<DslValidationErrorDto> Errors,
    GameRulesSnapshotDto? Rules = null,
    string? CanonicalDsl = null);

public sealed class DslRuleDraft
{
    public bool BurnFuel { get; set; } = true;
    public bool FollowHeading { get; set; }
    public bool CheckCollisions { get; set; }
    public GameBoundsDto? FieldBounds { get; set; }
    public int? MaxStep { get; set; }
    public IReadOnlyList<string>? AllowedCommands { get; set; }
    public int? CollisionDamage { get; set; }
    public HashSet<string> SeenDirectives { get; } = new(StringComparer.OrdinalIgnoreCase);

    public GameRulesSnapshotDto Build() => new(
        BurnFuel,
        FollowHeading,
        FieldBounds,
        MaxStep,
        AllowedCommands,
        CheckCollisions,
        CollisionDamage);
}

public sealed record DslParseContext(
    IReadOnlyDictionary<string, CommandDefinitionDto>? DefinedCommands,
    ICollection<DslValidationErrorDto> Errors);

internal interface IRuleDslDirective
{
    string CanonicalKey { get; }
    void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context);
}

/// <summary>
/// Strict safe DSL for world rules:
///   rule burn_fuel = on | off
///   rule follow_heading = on | off
///   rule check_collisions = on | off
///   rule field_bounds = [minX..maxX, minY..maxY] | off
///   rule max_step = &lt;1..50&gt; | off
///   allow [Move, Rotate, Fire, ...]
///   when collision -> warn | damage &lt;1..100&gt;
/// Also accepts rules.txt key = value lines while strictly rejecting nonsense, out-of-range numbers, unknown commands, and code injection.
/// </summary>
public static class GameRulesDsl
{
    public const int MaxSourceLength = 2000;
    public const int MaxLineCount = 40;
    public const int MinBoundCoord = -200;
    public const int MaxBoundCoord = 200;
    public const int MinArenaSpan = 10;
    public const int MinStepLimit = 1;
    public const int MaxStepLimit = 50;
    public const int MinCollisionDamage = 1;
    public const int MaxCollisionDamage = 100;

    private static readonly IReadOnlyDictionary<string, bool> BoolTokens =
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["on"] = true,
            ["true"] = true,
            ["yes"] = true,
            ["off"] = false,
            ["false"] = false,
            ["no"] = false
        };

    private static readonly IReadOnlyDictionary<string, IRuleDslDirective> Directives =
        new Dictionary<string, IRuleDslDirective>(StringComparer.OrdinalIgnoreCase)
        {
            ["burn_fuel"] = new BoolDirective("burn_fuel", (d, v) => d.BurnFuel = v),
            ["follow_heading"] = new BoolDirective("follow_heading", (d, v) => d.FollowHeading = v),
            ["check_collisions"] = new BoolDirective("check_collisions", (d, v) => d.CheckCollisions = v),
            ["field_bounds"] = new FieldBoundsDirective(),
            ["max_step"] = new MaxStepDirective(),
            ["allowed_commands"] = new AllowCommandsDirective(),
            ["on_collision"] = new CollisionActionDirective()
        };

    private static bool IsAllowedCharacter(char ch) =>
        (ch >= 'a' && ch <= 'z') ||
        (ch >= 'A' && ch <= 'Z') ||
        (ch >= '0' && ch <= '9') ||
        ch is ' ' or '\t' or '_' or '-' or '.' or ',' or '=' or '[' or ']' or '>' or '#' or '*';

    private sealed record StatementParser(
        Func<string, bool> Matches,
        Action<int, string, DslRuleDraft, DslParseContext> Parse);

    private static readonly IReadOnlyList<StatementParser> StatementParsers =
    [
        new(
            text => text.StartsWith("allow", StringComparison.OrdinalIgnoreCase)
                && (text.Length == 5 || char.IsWhiteSpace(text[5]) || text[5] == '['),
            (line, text, draft, context) => ApplyDirective(line, "allowed_commands", text[5..].Trim(), draft, context)),
        new(
            text => text.StartsWith("when", StringComparison.OrdinalIgnoreCase)
                && (text.Length == 4 || char.IsWhiteSpace(text[4])),
            (line, text, draft, context) => ParseWhenStatement(line, text[4..].Trim(), draft, context)),
        new(
            _ => true,
            ParseRuleAssignment)
    ];

    public static DslValidationResultDto ParseAndValidate(
        string? source,
        IReadOnlyDictionary<string, CommandDefinitionDto>? definedCommands = null)
    {
        var errors = new List<DslValidationErrorDto>();
        return ValidateEnvelope(source, errors) is { } rawLines
            ? ParseLines(rawLines, definedCommands, errors)
            : new DslValidationResultDto(false, errors);
    }

    private static string[]? ValidateEnvelope(string? source, List<DslValidationErrorDto> errors)
    {
        var empty = string.IsNullOrWhiteSpace(source);
        Guard.When(empty, () => errors.Add(new(1, "DSL пуст. Задайте хотя бы одно правило (например: rule burn_fuel = on).")));
        return Guard.Match(
            empty,
            () => (string[]?)null,
            () =>
            {
                var tooLong = source!.Length > MaxSourceLength;
                Guard.When(tooLong, () => errors.Add(new(1, $"DSL слишком длинный ({source.Length} симв., максимум {MaxSourceLength}).")));
                return Guard.Match(
                    tooLong,
                    () => (string[]?)null,
                    () =>
                    {
                        var rawLines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
                        var tooManyLines = rawLines.Length > MaxLineCount;
                        Guard.When(tooManyLines, () => errors.Add(new(MaxLineCount + 1, $"Слишком много строк ({rawLines.Length}, максимум {MaxLineCount}).")));
                        return tooManyLines ? null : rawLines;
                    });
            });
    }

    private static DslValidationResultDto ParseLines(
        string[] rawLines,
        IReadOnlyDictionary<string, CommandDefinitionDto>? definedCommands,
        List<DslValidationErrorDto> errors)
    {
        var draft = new DslRuleDraft();
        var context = new DslParseContext(definedCommands, errors);
        var activeStatements = 0;

        foreach (var (lineNum, lineWithoutComment) in rawLines
            .Select((raw, i) => (LineNum: i + 1, Text: StripComment(raw).Trim()))
            .Where(entry => entry.Text.Length > 0))
        {
            var badChar = FindForbiddenCharacter(lineWithoutComment);
            Guard.When(badChar is not null, () =>
                errors.Add(new(lineNum, $"Недопустимый символ '{badChar}'. Разрешены только латинские буквы, цифры, '_', '-', '..', ',', '=', '->', '[' и ']'.")));
            Guard.When(badChar is null, () =>
            {
                activeStatements++;
                StatementParsers.First(parser => parser.Matches(lineWithoutComment)).Parse(lineNum, lineWithoutComment, draft, context);
            });
        }

        Guard.When(activeStatements == 0 && errors.Count == 0, () => errors.Add(new(1, "DSL не содержит ни одного активного правила.")));

        var candidate = draft.Build();
        ValidateSemantics(candidate, definedCommands, errors);

        return errors.Count > 0
            ? new(false, errors)
            : new(true, errors, candidate, Format(candidate));
    }

    public static string Format(GameRulesSnapshotDto rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var sb = new StringBuilder();
        sb.Append("rule burn_fuel = ").AppendLine(rules.BurnFuel ? "on" : "off");
        sb.Append("rule follow_heading = ").AppendLine(rules.FollowHeading ? "on" : "off");
        sb.Append("rule check_collisions = ").AppendLine(rules.CheckCollisions ? "on" : "off");
        var boundsText = rules.FieldBounds is { } bounds
            ? $"[{bounds.MinX}..{bounds.MaxX}, {bounds.MinY}..{bounds.MaxY}]"
            : "off";
        sb.Append("rule field_bounds = ").AppendLine(boundsText);

        var maxStepText = rules.MaxStep is { } maxStep ? maxStep.ToString() : "off";
        sb.Append("rule max_step = ").AppendLine(maxStepText);

        var commandsText = rules.AllowedCommands is { Count: > 0 }
            ? string.Join(", ", rules.AllowedCommands)
            : "*";
        sb.Append($"allow [{commandsText}]").AppendLine();

        var collisionText = rules.CollisionDamage is { } dmg && dmg > 0 ? $"damage {dmg}" : "warn";
        sb.Append($"when collision -> {collisionText}");
        return sb.ToString();
    }

    private static char? FindForbiddenCharacter(string text) =>
        text.Where(ch => !IsAllowedCharacter(ch)).Select(ch => (char?)ch).FirstOrDefault();

    private static string StripComment(string line)
    {
        var hash = line.IndexOf('#');
        return hash >= 0 ? line[..hash] : line;
    }

    private static void ParseRuleAssignment(int line, string text, DslRuleDraft draft, DslParseContext context)
    {
        var body = text.StartsWith("rule", StringComparison.OrdinalIgnoreCase) &&
                   text.Length > 4 && char.IsWhiteSpace(text[4])
            ? text[5..].Trim()
            : text;

        var eq = body.IndexOf('=');
        Guard.When(eq <= 0, () =>
            context.Errors.Add(new(line, "Ожидалась конструкция вида 'rule <ключ> = <значение>', 'allow [...]' или 'when collision -> warn | damage N'.")));
        Guard.When(eq > 0, () =>
        {
            var key = body[..eq].Trim();
            var rhs = body[(eq + 1)..].Trim();
            var known = Directives.ContainsKey(key);
            Guard.When(!known, () =>
                context.Errors.Add(new(line, $"Неизвестное правило '{key}'. Допустимые ключи: {string.Join(", ", Directives.Keys)}.")));
            Guard.When(known, () => ApplyDirective(line, key, rhs, draft, context));
        });
    }

    private static void ParseWhenStatement(int line, string rest, DslRuleDraft draft, DslParseContext context)
    {
        var arrow = rest.IndexOf("->", StringComparison.Ordinal);
        Guard.When(arrow <= 0, () =>
            context.Errors.Add(new(line, "Ожидался синтаксис: 'when collision -> warn' или 'when collision -> damage <1..100>'.")));
        Guard.When(arrow > 0, () =>
        {
            var trigger = rest[..arrow].Trim();
            var action = rest[(arrow + 2)..].Trim();
            var isCollision = string.Equals(trigger, "collision", StringComparison.OrdinalIgnoreCase);
            Guard.When(!isCollision, () =>
                context.Errors.Add(new(line, $"Неизвестное событие '{trigger}'. Пока поддерживается только событие 'collision'.")));
            Guard.When(isCollision, () => ApplyDirective(line, "on_collision", action, draft, context));
        });
    }

    private static void ApplyDirective(int line, string key, string rhs, DslRuleDraft draft, DslParseContext context)
    {
        var directive = Directives[key];
        var added = draft.SeenDirectives.Add(directive.CanonicalKey);
        Guard.When(!added, () =>
            context.Errors.Add(new(line, $"Правило '{directive.CanonicalKey}' уже задано выше — дубликаты запрещены.")));
        Guard.When(added, () => directive.Apply(line, rhs, draft, context));
    }

    private static void ValidateSemantics(
        GameRulesSnapshotDto rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? definedCommands,
        ICollection<DslValidationErrorDto> errors)
    {
        Guard.When(rules.CollisionDamage is not null && !rules.CheckCollisions, () =>
            errors.Add(new(1, "Нельзя задать урон от столкновения ('damage'), когда 'check_collisions = off'.")));

        var coreErrors = new List<string>();
        GameRulePolicyCatalog.Validate(rules, definedCommands, coreErrors);
        foreach (var err in coreErrors)
            errors.Add(new(1, err));
    }

    private sealed class BoolDirective(string canonicalKey, Action<DslRuleDraft, bool> apply) : IRuleDslDirective
    {
        public string CanonicalKey => canonicalKey;

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var valid = BoolTokens.TryGetValue(rhs, out var parsed);
            Guard.When(!valid, () =>
                context.Errors.Add(new(line, $"Правило '{canonicalKey}' ожидает 'on' или 'off' (либо 'true'/'false'), получено '{rhs}'.")));
            Guard.When(valid, () => apply(draft, parsed));
        }
    }

    private sealed class FieldBoundsDirective : IRuleDslDirective
    {
        public string CanonicalKey => "field_bounds";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var isDisabled = (BoolTokens.TryGetValue(rhs, out var enabled) && !enabled) ||
                             string.Equals(rhs, "none", StringComparison.OrdinalIgnoreCase);
            Guard.When(isDisabled, () => draft.FieldBounds = null);
            Guard.When(!isDisabled, () => ApplyBounds(line, rhs, draft, context));
        }

        private static void ApplyBounds(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var parsed = TryParseRangeSyntax(rhs) is { Bounds: not null } rangeResult
                ? rangeResult
                : TryParseTupleSyntax(rhs);
            Guard.When(parsed.Bounds is not null, () => draft.FieldBounds = parsed.Bounds);
            Guard.When(parsed.Bounds is null, () =>
                context.Errors.Add(new(line, parsed.Error ?? "Правило 'field_bounds' ожидает '[minX..maxX, minY..maxY]' или 'off'.")));
        }

        private static (GameBoundsDto? Bounds, string? Error) TryParseRangeSyntax(string rhs)
        {
            var isBracketed = rhs.StartsWith('[') && rhs.EndsWith(']');
            return Guard.Match(
                !isBracketed,
                () => ((GameBoundsDto?)null, (string?)null),
                () =>
                {
                    var axes = rhs[1..^1].Trim().Split(',', StringSplitOptions.TrimEntries);
                    return axes.Length != 2
                        ? ((GameBoundsDto?)null, "Формат границ в квадратных скобках: '[minX..maxX, minY..maxY]', например '[-40..40, -25..25]'.")
                        : ParseAxisPairs(axes[0].Split("..", StringSplitOptions.TrimEntries), axes[1].Split("..", StringSplitOptions.TrimEntries));
                });
        }

        private static (GameBoundsDto? Bounds, string? Error) ParseAxisPairs(string[] xParts, string[] yParts)
        {
            int minX = 0, maxX = 0, minY = 0, maxY = 0;
            var parsed = xParts.Length == 2 && yParts.Length == 2
                && int.TryParse(xParts[0], out minX) && int.TryParse(xParts[1], out maxX)
                && int.TryParse(yParts[0], out minY) && int.TryParse(yParts[1], out maxY);
            return parsed
                ? ValidateBoundsDomain(minX, maxX, minY, maxY)
                : ((GameBoundsDto?)null, "Координаты границ должны быть целыми числами вида '[minX..maxX, minY..maxY]'.");
        }

        private static (GameBoundsDto? Bounds, string? Error) TryParseTupleSyntax(string rhs)
        {
            var skipTuple = rhs.Contains("..", StringComparison.Ordinal) || rhs.StartsWith('[') || rhs.EndsWith(']');
            return Guard.Match(
                skipTuple,
                () => ((GameBoundsDto?)null, (string?)null),
                () =>
                {
                    var parts = rhs.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    int minX = 0, maxX = 0, minY = 0, maxY = 0;
                    var parsed = parts.Length == 4
                        && int.TryParse(parts[0], out minX) && int.TryParse(parts[1], out maxX)
                        && int.TryParse(parts[2], out minY) && int.TryParse(parts[3], out maxY);
                    return parsed
                        ? ValidateBoundsDomain(minX, maxX, minY, maxY)
                        : ((GameBoundsDto?)null, "Правило 'field_bounds' ожидает '[minX..maxX, minY..maxY]' или 4 целых числа 'minX, maxX, minY, maxY'.");
                });
        }

        private static (GameBoundsDto? Bounds, string? Error) ValidateBoundsDomain(int minX, int maxX, int minY, int maxY)
        {
            var error = new (bool Invalid, string Message)[]
            {
                (minX < MinBoundCoord || maxX > MaxBoundCoord || minY < MinBoundCoord || maxY > MaxBoundCoord,
                    $"Координаты поля должны быть в пределах [{MinBoundCoord}..{MaxBoundCoord}]."),
                (minX >= maxX || minY >= maxY, "Требуется minX < maxX и minY < maxY."),
                (maxX - minX < MinArenaSpan || maxY - minY < MinArenaSpan,
                    $"Минимальный размер арены по каждой оси — {MinArenaSpan} ед.")
            }.Where(rule => rule.Invalid).Select(rule => rule.Message).FirstOrDefault();

            return error is not null
                ? ((GameBoundsDto?)null, error)
                : (new GameBoundsDto(minX, maxX, minY, maxY), (string?)null);
        }
    }

    private sealed class MaxStepDirective : IRuleDslDirective
    {
        public string CanonicalKey => "max_step";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var isDisabled = (BoolTokens.TryGetValue(rhs, out var enabled) && !enabled) ||
                             string.Equals(rhs, "none", StringComparison.OrdinalIgnoreCase);
            Guard.When(isDisabled, () => draft.MaxStep = null);
            Guard.When(!isDisabled, () =>
            {
                var valid = int.TryParse(rhs, out var step) && step >= MinStepLimit && step <= MaxStepLimit;
                Guard.When(valid, () => draft.MaxStep = step);
                Guard.When(!valid, () =>
                    context.Errors.Add(new(line, $"Правило 'max_step' должно быть целым числом от {MinStepLimit} до {MaxStepLimit} (или 'off').")));
            });
        }
    }

    private sealed class AllowCommandsDirective : IRuleDslDirective
    {
        public string CanonicalKey => "allowed_commands";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var bracketed = rhs.StartsWith('[') && rhs.EndsWith(']');
            var unmatchedBrackets = !bracketed && (rhs.Contains('[') || rhs.Contains(']'));
            var body = bracketed ? rhs[1..^1].Trim() : rhs;

            Guard.When(unmatchedBrackets, () =>
                context.Errors.Add(new(line, "Непарные скобки в 'allow [...]'. Пример: allow [Move, Rotate, Fire].")));
            Guard.When(!unmatchedBrackets && body == "*", () => draft.AllowedCommands = null);
            Guard.When(!unmatchedBrackets && body != "*", () => ParseCommandList(line, body, draft, context));
        }

        private static void ParseCommandList(int line, string body, DslRuleDraft draft, DslParseContext context)
        {
            var empty = string.IsNullOrWhiteSpace(body);
            Guard.When(empty, () => context.Errors.Add(new(line, "Список разрешённых команд не может быть пустым.")));
            Guard.When(!empty, () =>
            {
                var items = body.Split(',', StringSplitOptions.TrimEntries);
                var hasBlank = items.Any(string.IsNullOrWhiteSpace);
                Guard.When(hasBlank, () => context.Errors.Add(new(line, "Пустое имя команды или лишняя запятая в списке команд.")));
                Guard.When(!hasBlank, () => ValidateCommandItems(line, items, draft, context));
            });
        }

        private static void ValidateCommandItems(int line, string[] items, DslRuleDraft draft, DslParseContext context)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var error = items
                .Select(item =>
                    item.Contains(' ', StringComparison.Ordinal) ? $"Команды нужно разделять запятыми, найдено '{item}'." :
                    !seen.Add(item) ? $"Дубликат команды '{item}' в списке разрешённых команд." :
                    context.DefinedCommands is not null && !context.DefinedCommands.ContainsKey(item)
                        ? $"Неизвестная команда '{item}'. Доступные команды: {string.Join(", ", context.DefinedCommands.Keys)}."
                        : null)
                .FirstOrDefault(msg => msg is not null);

            Guard.When(error is not null, () => context.Errors.Add(new(line, error!)));
            Guard.When(error is null, () => draft.AllowedCommands = items);
        }
    }

    private sealed class CollisionActionDirective : IRuleDslDirective
    {
        public string CanonicalKey => "on_collision";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var isWarn = string.Equals(rhs, "warn", StringComparison.OrdinalIgnoreCase);
            Guard.When(isWarn, () => draft.CollisionDamage = null);
            Guard.When(!isWarn, () => ApplyDamage(line, rhs, draft, context));
        }

        private static void ApplyDamage(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var parts = rhs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int dmg = 0;
            var valid = parts.Length == 2
                && string.Equals(parts[0], "damage", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(parts[1], out dmg)
                && dmg >= MinCollisionDamage && dmg <= MaxCollisionDamage;

            Guard.When(valid, () => draft.CollisionDamage = dmg);
            Guard.When(!valid, () =>
                context.Errors.Add(new(line, $"Действие при столкновении ожидает 'warn' или 'damage <{MinCollisionDamage}..{MaxCollisionDamage}>'.")));
        }
    }
}

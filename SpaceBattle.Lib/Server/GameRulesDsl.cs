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

    public static DslValidationResultDto ParseAndValidate(
        string? source,
        IReadOnlyDictionary<string, CommandDefinitionDto>? definedCommands = null)
    {
        var errors = new List<DslValidationErrorDto>();
        if (string.IsNullOrWhiteSpace(source))
        {
            errors.Add(new(1, "DSL пуст. Задайте хотя бы одно правило (например: rule burn_fuel = on)."));
            return new(false, errors);
        }

        if (source.Length > MaxSourceLength)
        {
            errors.Add(new(1, $"DSL слишком длинный ({source.Length} симв., максимум {MaxSourceLength})."));
            return new(false, errors);
        }

        var normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rawLines = normalized.Split('\n');
        if (rawLines.Length > MaxLineCount)
        {
            errors.Add(new(MaxLineCount + 1, $"Слишком много строк ({rawLines.Length}, максимум {MaxLineCount})."));
            return new(false, errors);
        }

        var draft = new DslRuleDraft();
        var context = new DslParseContext(definedCommands, errors);
        var activeStatements = 0;

        for (var i = 0; i < rawLines.Length; i++)
        {
            var lineNum = i + 1;
            var lineWithoutComment = StripComment(rawLines[i]).Trim();
            if (lineWithoutComment.Length == 0)
                continue;

            var badChar = FindForbiddenCharacter(lineWithoutComment);
            if (badChar is { } ch)
            {
                errors.Add(new(lineNum, $"Недопустимый символ '{ch}'. Разрешены только латинские буквы, цифры, '_', '-', '..', ',', '=', '->', '[' и ']'."));
                continue;
            }

            activeStatements++;
            ParseStatement(lineNum, lineWithoutComment, draft, context);
        }

        if (activeStatements == 0 && errors.Count == 0)
            errors.Add(new(1, "DSL не содержит ни одного активного правила."));

        var candidate = draft.Build();
        ValidateSemantics(candidate, definedCommands, errors);

        if (errors.Count > 0)
            return new(false, errors);

        return new(true, errors, candidate, Format(candidate));
    }

    public static string Format(GameRulesSnapshotDto rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var sb = new StringBuilder();
        sb.Append("rule burn_fuel = ").AppendLine(rules.BurnFuel ? "on" : "off");
        sb.Append("rule follow_heading = ").AppendLine(rules.FollowHeading ? "on" : "off");
        sb.Append("rule check_collisions = ").AppendLine(rules.CheckCollisions ? "on" : "off");
        if (rules.FieldBounds is { } bounds)
            sb.Append($"rule field_bounds = [{bounds.MinX}..{bounds.MaxX}, {bounds.MinY}..{bounds.MaxY}]").AppendLine();
        else
            sb.AppendLine("rule field_bounds = off");

        if (rules.MaxStep is { } maxStep)
            sb.Append($"rule max_step = {maxStep}").AppendLine();
        else
            sb.AppendLine("rule max_step = off");

        var commandsText = rules.AllowedCommands is { Count: > 0 }
            ? string.Join(", ", rules.AllowedCommands)
            : "*";
        sb.Append($"allow [{commandsText}]").AppendLine();

        var collisionText = rules.CollisionDamage is { } dmg && dmg > 0 ? $"damage {dmg}" : "warn";
        sb.Append($"when collision -> {collisionText}");
        return sb.ToString();
    }

    private static char? FindForbiddenCharacter(string text)
    {
        foreach (var ch in text)
        {
            if (!IsAllowedCharacter(ch))
                return ch;
        }
        return null;
    }

    private static string StripComment(string line)
    {
        var hash = line.IndexOf('#');
        return hash >= 0 ? line[..hash] : line;
    }

    private static void ParseStatement(int line, string text, DslRuleDraft draft, DslParseContext context)
    {
        if (text.StartsWith("allow", StringComparison.OrdinalIgnoreCase) &&
            (text.Length == 5 || char.IsWhiteSpace(text[5]) || text[5] == '['))
        {
            ApplyDirective(line, "allowed_commands", text[5..].Trim(), draft, context);
            return;
        }

        if (text.StartsWith("when", StringComparison.OrdinalIgnoreCase) &&
            (text.Length == 4 || char.IsWhiteSpace(text[4])))
        {
            ParseWhenStatement(line, text[4..].Trim(), draft, context);
            return;
        }

        var body = text.StartsWith("rule", StringComparison.OrdinalIgnoreCase) &&
                   text.Length > 4 && char.IsWhiteSpace(text[4])
            ? text[5..].Trim()
            : text;

        var eq = body.IndexOf('=');
        if (eq <= 0)
        {
            context.Errors.Add(new(line, "Ожидалась конструкция вида 'rule <ключ> = <значение>', 'allow [...]' или 'when collision -> warn | damage N'."));
            return;
        }

        var key = body[..eq].Trim();
        var rhs = body[(eq + 1)..].Trim();
        if (!Directives.ContainsKey(key))
        {
            var available = string.Join(", ", Directives.Keys);
            context.Errors.Add(new(line, $"Неизвестное правило '{key}'. Допустимые ключи: {available}."));
            return;
        }

        ApplyDirective(line, key, rhs, draft, context);
    }

    private static void ParseWhenStatement(int line, string rest, DslRuleDraft draft, DslParseContext context)
    {
        var arrow = rest.IndexOf("->", StringComparison.Ordinal);
        if (arrow <= 0)
        {
            context.Errors.Add(new(line, "Ожидался синтаксис: 'when collision -> warn' или 'when collision -> damage <1..100>'."));
            return;
        }

        var trigger = rest[..arrow].Trim();
        var action = rest[(arrow + 2)..].Trim();
        if (!string.Equals(trigger, "collision", StringComparison.OrdinalIgnoreCase))
        {
            context.Errors.Add(new(line, $"Неизвестное событие '{trigger}'. Пока поддерживается только событие 'collision'."));
            return;
        }

        ApplyDirective(line, "on_collision", action, draft, context);
    }

    private static void ApplyDirective(int line, string key, string rhs, DslRuleDraft draft, DslParseContext context)
    {
        var directive = Directives[key];
        if (!draft.SeenDirectives.Add(directive.CanonicalKey))
        {
            context.Errors.Add(new(line, $"Правило '{directive.CanonicalKey}' уже задано выше — дубликаты запрещены."));
            return;
        }

        directive.Apply(line, rhs, draft, context);
    }

    private static void ValidateSemantics(
        GameRulesSnapshotDto rules,
        IReadOnlyDictionary<string, CommandDefinitionDto>? definedCommands,
        ICollection<DslValidationErrorDto> errors)
    {
        if (rules.CollisionDamage is not null && !rules.CheckCollisions)
            errors.Add(new(1, "Нельзя задать урон от столкновения ('damage'), когда 'check_collisions = off'."));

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
            if (!BoolTokens.TryGetValue(rhs, out var parsed))
            {
                context.Errors.Add(new(line, $"Правило '{canonicalKey}' ожидает 'on' или 'off' (либо 'true'/'false'), получено '{rhs}'."));
                return;
            }

            apply(draft, parsed);
        }
    }

    private sealed class FieldBoundsDirective : IRuleDslDirective
    {
        public string CanonicalKey => "field_bounds";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            if (BoolTokens.TryGetValue(rhs, out var enabled) && !enabled ||
                string.Equals(rhs, "none", StringComparison.OrdinalIgnoreCase))
            {
                draft.FieldBounds = null;
                return;
            }

            if (TryParseRangeSyntax(rhs, out var bounds, out var error) ||
                TryParseTupleSyntax(rhs, out bounds, out error))
            {
                draft.FieldBounds = bounds;
                return;
            }

            context.Errors.Add(new(line, error ?? "Правило 'field_bounds' ожидает '[minX..maxX, minY..maxY]' или 'off'."));
        }

        private static bool TryParseRangeSyntax(string rhs, out GameBoundsDto? bounds, out string? error)
        {
            bounds = null;
            error = null;
            if (!rhs.StartsWith('[') || !rhs.EndsWith(']'))
                return false;

            var inner = rhs[1..^1].Trim();
            var axes = inner.Split(',', StringSplitOptions.TrimEntries);
            if (axes.Length != 2)
            {
                error = "Формат границ в квадратных скобках: '[minX..maxX, minY..maxY]', например '[-40..40, -25..25]'.";
                return false;
            }

            var xParts = axes[0].Split("..", StringSplitOptions.TrimEntries);
            var yParts = axes[1].Split("..", StringSplitOptions.TrimEntries);
            if (xParts.Length != 2 || yParts.Length != 2 ||
                !int.TryParse(xParts[0], out var minX) || !int.TryParse(xParts[1], out var maxX) ||
                !int.TryParse(yParts[0], out var minY) || !int.TryParse(yParts[1], out var maxY))
            {
                error = "Координаты границ должны быть целыми числами вида '[minX..maxX, minY..maxY]'.";
                return false;
            }

            return ValidateBoundsDomain(minX, maxX, minY, maxY, out bounds, out error);
        }

        private static bool TryParseTupleSyntax(string rhs, out GameBoundsDto? bounds, out string? error)
        {
            bounds = null;
            error = null;
            if (rhs.Contains("..", StringComparison.Ordinal) || rhs.StartsWith('[') || rhs.EndsWith(']'))
                return false;

            var parts = rhs.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 4 ||
                !int.TryParse(parts[0], out var minX) || !int.TryParse(parts[1], out var maxX) ||
                !int.TryParse(parts[2], out var minY) || !int.TryParse(parts[3], out var maxY))
            {
                error = "Правило 'field_bounds' ожидает '[minX..maxX, minY..maxY]' или 4 целых числа 'minX, maxX, minY, maxY'.";
                return false;
            }

            return ValidateBoundsDomain(minX, maxX, minY, maxY, out bounds, out error);
        }

        private static bool ValidateBoundsDomain(
            int minX, int maxX, int minY, int maxY,
            out GameBoundsDto? bounds, out string? error)
        {
            bounds = null;
            error = null;

            if (minX < MinBoundCoord || maxX > MaxBoundCoord || minY < MinBoundCoord || maxY > MaxBoundCoord)
            {
                error = $"Координаты поля должны быть в пределах [{MinBoundCoord}..{MaxBoundCoord}].";
                return false;
            }

            if (minX >= maxX || minY >= maxY)
            {
                error = "Требуется minX < maxX и minY < maxY.";
                return false;
            }

            if (maxX - minX < MinArenaSpan || maxY - minY < MinArenaSpan)
            {
                error = $"Минимальный размер арены по каждой оси — {MinArenaSpan} ед.";
                return false;
            }

            bounds = new GameBoundsDto(minX, maxX, minY, maxY);
            return true;
        }
    }

    private sealed class MaxStepDirective : IRuleDslDirective
    {
        public string CanonicalKey => "max_step";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            if (BoolTokens.TryGetValue(rhs, out var enabled) && !enabled ||
                string.Equals(rhs, "none", StringComparison.OrdinalIgnoreCase))
            {
                draft.MaxStep = null;
                return;
            }

            if (!int.TryParse(rhs, out var step) || step < MinStepLimit || step > MaxStepLimit)
            {
                context.Errors.Add(new(line, $"Правило 'max_step' должно быть целым числом от {MinStepLimit} до {MaxStepLimit} (или 'off')."));
                return;
            }

            draft.MaxStep = step;
        }
    }

    private sealed class AllowCommandsDirective : IRuleDslDirective
    {
        public string CanonicalKey => "allowed_commands";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            var body = rhs;
            if (rhs.StartsWith('[') && rhs.EndsWith(']'))
                body = rhs[1..^1].Trim();
            else if (rhs.Contains('[') || rhs.Contains(']'))
            {
                context.Errors.Add(new(line, "Непарные скобки в 'allow [...]'. Пример: allow [Move, Rotate, Fire]."));
                return;
            }

            if (body == "*")
            {
                draft.AllowedCommands = null;
                return;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                context.Errors.Add(new(line, "Список разрешённых команд не может быть пустым."));
                return;
            }

            var items = body.Split(',', StringSplitOptions.TrimEntries);
            if (items.Any(string.IsNullOrWhiteSpace))
            {
                context.Errors.Add(new(line, "Пустое имя команды или лишняя запятая в списке команд."));
                return;
            }

            var unique = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item.Contains(' ', StringComparison.Ordinal))
                {
                    context.Errors.Add(new(line, $"Команды нужно разделять запятыми, найдено '{item}'."));
                    return;
                }

                if (!seen.Add(item))
                {
                    context.Errors.Add(new(line, $"Дубликат команды '{item}' в списке разрешённых команд."));
                    return;
                }

                if (context.DefinedCommands is not null && !context.DefinedCommands.ContainsKey(item))
                {
                    var known = string.Join(", ", context.DefinedCommands.Keys);
                    context.Errors.Add(new(line, $"Неизвестная команда '{item}'. Доступные команды: {known}."));
                    return;
                }

                unique.Add(item);
            }

            draft.AllowedCommands = unique;
        }
    }

    private sealed class CollisionActionDirective : IRuleDslDirective
    {
        public string CanonicalKey => "on_collision";

        public void Apply(int line, string rhs, DslRuleDraft draft, DslParseContext context)
        {
            if (string.Equals(rhs, "warn", StringComparison.OrdinalIgnoreCase))
            {
                draft.CollisionDamage = null;
                return;
            }

            var parts = rhs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 &&
                string.Equals(parts[0], "damage", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(parts[1], out var dmg) &&
                dmg >= MinCollisionDamage && dmg <= MaxCollisionDamage)
            {
                draft.CollisionDamage = dmg;
                return;
            }

            context.Errors.Add(new(line, $"Действие при столкновении ожидает 'warn' или 'damage <{MinCollisionDamage}..{MaxCollisionDamage}>'."));
        }
    }
}

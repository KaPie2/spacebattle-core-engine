using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

public class RuleBoundaryTests
{
    [Theory]
    [InlineData("rule")]
    [InlineData("rules = on")]
    [InlineData("when")]
    [InlineData("whenever")]
    [InlineData("when fire -> warn")]
    [InlineData("when collision -> damage")]
    [InlineData("when collision -> hit 1")]
    [InlineData("when collision -> damage x")]
    [InlineData("when collision -> damage 0")]
    [InlineData("when collision -> damage 101")]
    [InlineData("max_step = on")]
    [InlineData("max_step = 0")]
    [InlineData("max_step = 51")]
    [InlineData("allow")]
    [InlineData("allow [Move")]
    [InlineData("allow Move]")]
    [InlineData("allow Move,,Rotate")]
    [InlineData("allow Move Rotate")]
    [InlineData("allow[Move,Move]")]
    [InlineData("allow [Unknown]")]
    [InlineData("field_bounds = on")]
    [InlineData("field_bounds = [0..10]")]
    [InlineData("field_bounds = [0,0..10]")]
    [InlineData("field_bounds = [0..10,0]")]
    [InlineData("field_bounds = [0..10,0..10")]
    [InlineData("field_bounds = 0,10,0,10]")]
    [InlineData("field_bounds = -201 10 0 10")]
    [InlineData("field_bounds = 0 201 0 10")]
    [InlineData("field_bounds = 0 10 -201 10")]
    [InlineData("field_bounds = 0 10 0 201")]
    [InlineData("field_bounds = 0 10 0 9")]
    [InlineData("field_bounds = 0 10 1 0")]
    [InlineData("field_bounds = 0 9 0 10")]
    [InlineData("field_bounds = 10 0 0 10")]
    public void InvalidStatementReportsItsLineWithoutPublishingPartialRules(string statement)
    {
        var result = GameRulesDsl.ParseAndValidate("burn_fuel = off\n" + statement, GameRulePolicyCatalog.DefaultCommands());
        Assert.False(result.Valid);
        Assert.Contains(result.Errors, error => error.Line == 2);
        Assert.Null(result.Rules);
        Assert.Null(result.CanonicalDsl);
    }

    [Fact]
    public void SourceLimitsIncludeCommentsAndBlankLines()
    {
        const string rule = "burn_fuel = on #";
        var longest = rule.PadRight(GameRulesDsl.MaxSourceLength, 'a');
        var mostLines = new string('\n', GameRulesDsl.MaxLineCount - 1) + rule;
        foreach (var source in new[] { longest, mostLines })
        {
            Assert.True(GameRulesDsl.ParseAndValidate(source).Valid);
            Assert.False(GameRulesDsl.ParseAndValidate(source + "\n").Valid);
        }
        Assert.False(GameRulesDsl.ParseAndValidate("# no rules").Valid);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("none")]
    public void DisabledLimitsAndWildcardLeaveAllCommandsAvailable(string token)
    {
        var parsed = GameRulesDsl.ParseAndValidate($"max_step = {token}\nfield_bounds = {token}\nallow *\nwhen collision -> warn");
        Assert.True(parsed.Valid);
        Assert.Null(parsed.Rules!.FieldBounds);
        Assert.Null(parsed.Rules.MaxStep);
        Assert.Null(parsed.Rules.CollisionDamage);
        Assert.Equal(2, GameRulePolicyCatalog.ResolveEffectiveCommands(parsed.Rules, GameRulePolicyCatalog.DefaultCommands()).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EveryCoordinateMustBeAnInteger(int index)
    {
        string[] coords = ["0", "10", "0", "10"];
        coords[index] = "x";
        var tuple = "field_bounds = " + string.Join(",", coords);
        Assert.Throws<FormatException>(() => GameRulesTxtParser.Parse(tuple));
        Assert.False(GameRulesDsl.ParseAndValidate(tuple).Valid);
        Assert.False(GameRulesDsl.ParseAndValidate($"field_bounds = [{coords[0]}..{coords[1]}, {coords[2]}..{coords[3]}]").Valid);
    }

    [Theory]
    [InlineData("field_bounds = 0 1")]
    [InlineData("field_bounds = 2 1 0 1")]
    [InlineData("field_bounds = 0 1 2 1")]
    [InlineData("allowed_commands = ,")]
    [InlineData("burn_fuel = sometimes")]
    [InlineData("max_step = x")]
    [InlineData("max_step = 0")]
    [InlineData("burn_fuel")]
    public void InvalidTextRuleIncludesLineNumber(string rule)
    {
        var error = Assert.Throws<FormatException>(() => GameRulesTxtParser.Parse("; comment\r\n" + rule));
        Assert.Contains("line 2", error.Message);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("")]
    public void UnrestrictedTextCatalog(string commands)
    {
        var rules = GameRulesTxtParser.Parse($"check_collisions = true # enabled\nallowed_commands = {commands}");
        Assert.True(rules.CheckCollisions);
        Assert.Null(rules.AllowedCommands);
    }

    [Fact]
    public void CatalogCollectsIndependentDefinitionErrors()
    {
        var errors = new List<string>();
        GameRulePolicyCatalog.Validate(null, new Dictionary<string, CommandDefinitionDto>
        {
            [" "] = new([]),
            ["Missing"] = null!,
            ["MissingSteps"] = new(null!),
            ["Empty"] = new([]),
            ["Blank"] = new([" "]),
            ["BadArgs"] = new(["Ship.Move"], new Dictionary<string, CommandArgumentSpecDto>
            {
                [" "] = new(),
                ["missing"] = null!,
                ["unknown"] = new("double"),
                ["range"] = new("int", Min: 2, Max: 1),
                ["vector"] = new("int[]", Length: 0),
                ["low"] = new("int", Min: 0, Default: -1),
                ["high"] = new("int", Max: 1, Default: 2)
            })
        }, errors);
        Assert.Equal(12, errors.Count);
        foreach (var name in new[] { "Missing", "MissingSteps", "Empty", "Blank", "missing", "unknown", "range", "vector", "low", "high" })
            Assert.Contains(errors, e => e.Contains($"'{name}'"));
    }

    [Fact]
    public void RulesValidateIndependentlyOfCatalog()
    {
        var errors = new List<string>();
        GameRulePolicyCatalog.Validate(new(FieldBounds: new(1, 0, 0, 1), AllowedCommands: [" "],
            MaxStep: 0, CheckCollisions: true, CollisionDamage: 0), null, errors);
        Assert.Equal(4, errors.Count);
        errors.Clear();
        GameRulePolicyCatalog.Validate(new(FieldBounds: new(0, 1, 1, 0), MaxStep: 51,
            AllowedCommands: ["*", "Unknown"], CollisionDamage: 101), new Dictionary<string, CommandDefinitionDto>(), errors);
        Assert.Equal(6, errors.Count);
        var commands = GameRulePolicyCatalog.DefaultCommands();
        foreach (string[] allowed in new string[][] { [], ["*"] })
            Assert.Equal(2, GameRulePolicyCatalog.ResolveEffectiveCommands(new(AllowedCommands: allowed), commands).Count);
        Assert.Throws<ArgumentException>(() => GameRulePolicyCatalog.ResolveEffectiveCommands(new(AllowedCommands: ["Unknown"]), commands));
    }

    private static readonly HashSet<string> Ships = ["ship"];
    private static readonly CommandDefinitionDto Definition = new(["Ship.Move"], new Dictionary<string, CommandArgumentSpecDto>
    {
        ["objectId"] = new("objectId", Required: true),
        ["label"] = new(),
        ["speed"] = new("int", Min: 0, Max: 2, Default: 1),
        ["point"] = new("int[]", Min: -1, Max: 1, Length: 2)
    });

    [Theory]
    [InlineData("label", "null")]
    [InlineData("label", "\" \"")]
    [InlineData("speed", "\"1\"")]
    [InlineData("speed", "1.5")]
    [InlineData("speed", "-1")]
    [InlineData("speed", "3")]
    [InlineData("point", "1")]
    [InlineData("point", "[0]")]
    [InlineData("point", "[0,null]")]
    [InlineData("point", "[0,1.1]")]
    [InlineData("point", "[0,2]")]
    [InlineData("point", "[-2,0]")]
    [InlineData("other", "0")]
    public void RejectsMalformedOptionalArguments(string name, string value)
    {
        using var args = JsonDocument.Parse($$"""{"objectId":"ship","{{name}}":{{value}}}""");
        Reject(Definition, args.RootElement);
    }

    private static void Reject(CommandDefinitionDto definition, JsonElement args)
    {
        var error = Assert.Throws<InvalidOperationException>(() => CommandArgumentBinder.Bind(definition, args, Ships));
        Assert.Equal(SubmissionReasons.InvalidArguments, error.Message);
    }

    [Fact]
    public void ObjectIdMustResolveEvenWithCustomSpecs()
    {
        Reject(Definition, default);
        Reject(Definition, JsonSerializer.SerializeToElement(new { }));
        Reject(Definition, JsonSerializer.SerializeToElement(new { objectId = 1 }));
        Reject(new(["Ship.Move"]), JsonSerializer.SerializeToElement(new { }));
        foreach (var type in new[] { "string", "int", "unknown", "objectId" })
        {
            var def = new CommandDefinitionDto(["Ship.Move"], new Dictionary<string, CommandArgumentSpecDto> { ["objectId"] = new(type) });
            Reject(def, type == "int" ? JsonSerializer.SerializeToElement(new { objectId = 1 }) :
                JsonSerializer.SerializeToElement(new { objectId = "other" }));
        }
    }

    [Fact]
    public void BinderKeepsInclusiveLimitsAndOnlyDefaultsMissingArguments()
    {
        var args = JsonSerializer.SerializeToElement(new { objectId = "ship", label = "A", point = new[] { -1, 1 } });
        var bound = CommandArgumentBinder.Bind(Definition, args, Ships).Arguments;
        Assert.Equal("A", bound["label"]);
        Assert.Equal(1, bound["speed"]);
        Assert.Equal(new[] { -1, 1 }, Assert.IsType<int[]>(bound["point"]));
        var open = new CommandDefinitionDto(["Ship.Move"], new Dictionary<string, CommandArgumentSpecDto>
        {
            ["objectId"] = new("objectId"),
            ["speed"] = new("int", Default: 0),
            ["point"] = new("int[]")
        });
        var errors = new List<string>();
        GameRulePolicyCatalog.Validate(null, new Dictionary<string, CommandDefinitionDto> { ["Open"] = open, ["Bounded"] = Definition }, errors);
        Assert.Empty(errors);
        var input = JsonSerializer.SerializeToElement(new { objectId = "ship", speed = 2, point = new[] { -2 } });
        Assert.Equal(2, CommandArgumentBinder.Bind(open, input, Ships).Arguments["speed"]);
        Assert.Equal(2, CommandArgumentBinder.Bind(Definition, JsonSerializer.SerializeToElement(new { objectId = "ship", speed = 2 }), Ships).Arguments["speed"]);
    }
}

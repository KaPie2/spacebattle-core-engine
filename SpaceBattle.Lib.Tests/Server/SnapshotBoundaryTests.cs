using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

public class SnapshotBoundaryTests
{
    [Theory]
    [InlineData(-1, 100, false)]
    [InlineData(0, 0, false)]
    [InlineData(101, null, false)]
    [InlineData(51, 50, false)]
    [InlineData(0, 50, true)]
    [InlineData(100, null, true)]
    [InlineData(null, 120, true)]
    [InlineData(120, 120, true)]
    public void HealthMustFitEffectiveMaximum(int? health, int? max, bool valid)
    {
        var item = new GameObjectSnapshotDto("s", [0], [1], Health: health, MaxHealth: max);
        var validator = new ServerSnapshotValidatorBuilder();
        validator.BeginServer(1, 0);
        validator.BeginGame("g", 0, "w");
        validator.AddObject(item);
        validator.EndGame();
        validator.EndServer();
        Assert.Equal(valid, validator.IsValid);
        if (!valid)
        {
            Assert.Contains("health", Assert.Single(validator.Errors));
            return;
        }
        var values = item.ToProperties();
        Assert.Equal(health ?? max ?? Ship.DefaultHealth, values["Health"]);
        var captured = GameObjectSnapshotDto.Capture("s", values);
        var restored = captured.ToProperties();
        Assert.Equal(values["MaxHealth"], restored["MaxHealth"]);
        Assert.Equal(values["Health"], restored["Health"]);
    }

    [Fact]
    public void LegacyObjectsOmitDefaultHealthButPreserveDamage()
    {
        var properties = new GameObjectSnapshotDto("s", [0], [1]).ToProperties();
        properties.Remove("Health");
        properties.Remove("MaxHealth");
        var legacy = GameObjectSnapshotDto.Capture("s", properties);
        Assert.Null(legacy.Health);
        Assert.Null(legacy.MaxHealth);
        properties["Health"] = 35;
        Assert.Equal(35, GameObjectSnapshotDto.Capture("s", properties).Health);
        properties["MaxHealth"] = 150;
        properties["Health"] = 100;
        Assert.Equal(150, GameObjectSnapshotDto.Capture("s", properties).MaxHealth);
        properties["Angle"] = new Angle([0, 0]);
        Assert.Throws<InvalidOperationException>(() => GameObjectSnapshotDto.Capture("s", properties));
    }

    [Theory]
    [InlineData(null, "Move", "ship", null)]
    [InlineData("Move", "Move", "missing", "invalid arguments")]
    [InlineData("Move", "Rotate", "ship", "not allowed")]
    [InlineData("Missing", "Move", "ship", "not defined")]
    public void PendingCommandMustBindAgainstRestoredPolicy(string? allowed, string command, string ship, string? error)
    {
        var validator = new ServerSnapshotValidatorBuilder();
        validator.BeginServer(1, 0);
        validator.BeginGame("g", 0, "w");
        validator.AddObject(new("ship", [0], [1]));
        validator.AddPendingCommand(new("g", command, JsonSerializer.SerializeToElement(new { objectId = ship }), 0));
        validator.ConfigureGamePolicy(allowed is null ? null : new(AllowedCommands: [allowed]), GameRulePolicyCatalog.DefaultCommands());
        validator.EndGame();
        validator.EndServer();
        Assert.Equal(error is null, validator.IsValid);
        if (error is not null) Assert.Contains(validator.Errors, message => message.Contains(error));
    }

    [Fact]
    public void MissingSnapshotOrGameContextIsRejected()
    {
        var serializer = new JsonServerSnapshotSerializer();
        Assert.Throws<ArgumentNullException>(() => serializer.Serialize(null!));
        Assert.Throws<ArgumentException>(() => serializer.Deserialize("null"));
        Assert.Throws<ArgumentNullException>(() => new MacroSnapshotBuilder(null!));
        var document = new ServerSnapshotDocumentBuilder();
        document.BeginServer(1, 0);
        Assert.Throws<InvalidOperationException>(() => document.ConfigureGamePolicy(new(), null));
    }
}

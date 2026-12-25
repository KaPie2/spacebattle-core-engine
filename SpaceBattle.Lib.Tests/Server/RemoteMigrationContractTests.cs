using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed class RemoteMigrationContractTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static GameMigrationPackage Package() =>
        new("op-1", "game-1", "srv-a", "srv-b", 3,
            new GameStateSnapshotDto([new("ship-1", [1, 2], [1, 2], 3, 2, 90, 10, 8)]),
            ServerSnapshotReader.SupportedFormatVersion);

    [Fact]
    public void Package_RoundTripPreservesShipAndGameIdentityWithoutLocalRoute()
    {
        var json = JsonSerializer.SerializeToElement(Package(), Web);
        Assert.False(json.TryGetProperty("workerId", out _));
        Assert.False(json.TryGetProperty("pendingCommands", out _));
        var package = json.Deserialize<GameMigrationPackage>(Web)!;
        package.ValidateFor("srv-b");
        Assert.Equal(("op-1", "game-1", "srv-a", "srv-b", 3L),
            (package.OperationId, package.GameId, package.SourceServerId, package.TargetServerId, package.Generation));
        var ship = Assert.Single(package.State.Objects);
        Assert.Equal("ship-1", ship.Id);
        Assert.Equal(new[] { 1, 2 }, ship.Position);
        Assert.Equal(new[] { 1, 2 }, ship.Velocity);
        Assert.Equal((3, 2, 8), (ship.Direction, ship.AngularVelocity, ship.AngleDenominator));
        Assert.Equal((90, 10), (ship.FuelLevel, ship.FuelConsumption));
    }

    [Fact]
    public void Package_RejectsWrongPeerInvalidMetadataAndUndrainedGame()
    {
        var package = Package();
        var command = new CommandRequestDto("game-1", "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 3);
        var invalid = new[]
        {
            package with { OperationId = " " },
            package with { GameId = "" },
            package with { SourceServerId = "" },
            package with { SourceServerId = "srv-b" },
            package with { TargetServerId = "another" },
            package with { Generation = -1 },
            package with { FormatVersion = 0 },
            package with { State = null! },
            package with { State = package.State with { Objects = null! } },
            package with { State = package.State with { PendingCommands = [command] } }
        };
        Assert.All(invalid, item => Assert.ThrowsAny<ArgumentException>(() => item.ValidateFor("srv-b")));
    }

    [Theory]
    [InlineData(RemoteAckStatus.Accepted, MigrationStatus.Completed)]
    [InlineData(RemoteAckStatus.AlreadyAccepted, MigrationStatus.Completed)]
    [InlineData(RemoteAckStatus.Rejected, MigrationStatus.Rejected)]
    public void MatchingAck_ProducesStableResult(RemoteAckStatus ack, MigrationStatus expected)
    {
        var reason = ack == RemoteAckStatus.Rejected ? "busy" : null;
        var result = MigrationResult.FromAck(Package(), new("op-1", ack, reason));
        Assert.Equal(new MigrationResult("op-1", "game-1", "srv-b", expected, reason), result);
        Assert.Same(result, result.Reconcile(RemoteOperationLookupStatus.NotFound));
        Assert.Equal(expected.ToString(), JsonSerializer.SerializeToElement(result, Web).GetProperty("status").GetString());
    }

    [Fact]
    public void LostOrUnrelatedAck_RemainsIndeterminateUntilExplicitDecision()
    {
        var package = Package();
        var pending = MigrationResult.FromAck(package, null);
        Assert.Equal(MigrationStatus.Indeterminate, pending.Status);
        Assert.Equal(pending, MigrationResult.FromAck(package, new("op-2", RemoteAckStatus.Accepted)));
        Assert.Equal(pending, MigrationResult.FromAck(package, new("op-1", (RemoteAckStatus)99)));
        Assert.Equal(pending, pending.Reconcile(RemoteOperationLookupStatus.NotFound));
        Assert.Equal(MigrationStatus.Completed, pending.Reconcile(RemoteOperationLookupStatus.Completed).Status);
        Assert.Equal(MigrationStatus.Rejected, pending.Reconcile(RemoteOperationLookupStatus.Rejected).Status);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RemoteMigrationAck>("""{"operationId":"op-1"}""", Web));
    }

    [Fact]
    public void LateCommand_PreservesCommandIdWithoutLocalWebSocketChannel()
    {
        var late = new RemoteCommandEnvelope("game-1", "Move",
            JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 3, "late-1");
        var json = JsonSerializer.SerializeToElement(late, Web);
        Assert.False(json.TryGetProperty("resultChannelId", out _));
        var request = json.Deserialize<CommandRequestDto>(Web)!;
        Assert.Null(new CommandRequestValidator().Validate(request));
        Assert.Equal(("game-1", "Move", 3L, "late-1"), (request.GameId, request.Command, request.Generation, request.CommandId));
        Assert.Equal("ship-1", request.Arguments.GetProperty("objectId").GetString());
    }
}

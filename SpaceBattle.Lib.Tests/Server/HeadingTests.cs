using System.Text.Json;
using App;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

[Collection(IoCTestCollection.Name)]
public sealed class HeadingTests : IDisposable
{
    private readonly GameScopeFactory _scopes = new(() => { });
    private readonly ConfiguredGameFactory _factory;

    public HeadingTests()
    {
        new App.Scopes.InitCommand().Execute();
        _factory = new ConfiguredGameFactory(_scopes, _ => { });
    }

    public void Dispose() => Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();

    [Fact]
    public void OldSnapshotsDeriveSpeedFromVelocityAndRejectInvalidSpeed()
    {
        var snapshot = new ShipSnapshot { ShipId = "s", Position = [0, 0], Velocity = [3, 4], Direction = [0, 360] };
        var restored = Ship.FromSnapshot(snapshot);
        Assert.Equal(5, restored.Speed);
        restored.Velocity = new NVector(0, 2);
        Assert.Equal(2, restored.Speed);
        snapshot.Speed = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => Ship.FromSnapshot(snapshot));
    }

    private void Rotate(GameSession game)
    {
        var args = JsonSerializer.SerializeToElement(new { objectId = "s" });
        var command = _factory.CreateCommandFactory().Create(new("g", "Rotate", args, 0));
        _scopes.Execute(game.Scope, command);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, true)]
    [InlineData(1, false)]
    public void TurnsAndJsonRestorePreserveSpeed(int step, bool follow)
    {
        var options = new GameOptions
        {
            Id = "g",
            Objects = [new() { Id = "s", Position = [0, 0], Velocity = [5, 0], Direction = [0, 8], AngleVelocity = [step, 8] }]
        };
        var game = _factory.Create(options, new(FollowHeading: follow), null);
        Assert.Null(_factory.CaptureDrained("g").Objects.Single().Speed);
        Rotate(game);
        var json = JsonSerializer.Serialize(_factory.CaptureDrained("g"));
        var snapshot = JsonSerializer.Deserialize<GameStateSnapshotDto>(json)!;
        Assert.Equal(follow ? 5d : (double?)null, snapshot.Objects.Single().Speed);
        Assert.Equal(follow ? new[] { 4, 4 * step } : [5, 0], snapshot.Objects.Single().Velocity);
        var restored = ServerRecoveryBootstrap.FromState("g", 0, snapshot);
        _factory.Detach("g");
        game = _factory.Create(restored, snapshot.Rules, snapshot.Commands);
        Rotate(game);
        Assert.Equal(follow ? new[] { 0, 5 * step } : [5, 0], _factory.CaptureDrained("g").Objects.Single().Velocity);
        for (var i = 2; i < 80; i++) Rotate(game);
        var ship = _factory.CaptureDrained("g").Objects.Single();
        Assert.Equal(0, ship.Direction);
        Assert.Equal(new[] { 5, 0 }, ship.Velocity);
        Assert.Equal(step, ship.AngularVelocity);
    }
}

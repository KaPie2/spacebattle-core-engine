// Opt-in observations for D5–D6 and scope restoration. These assertions reproduce findings, not acceptance criteria.
using System.Net;
using System.Net.Http.Json;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public async Task P5Probe_ExitRestore()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p5-{Guid.NewGuid():N}.json");
        try
        {
            var options = Options();
            options.SaveSnapshotPath = path;
            await using (var first = await RunningServer.Start(options))
            {
                using var exit = await first.Client.PostAsync("/games/game-1/exit", null);
                exit.EnsureSuccessStatusCode();
                using var before = await first.Client.PostAsJsonAsync("/commands", Request());
                Assert.Equal(HttpStatusCode.BadRequest, before.StatusCode);
                await first.App.StopAsync().WaitAsync(Timeout);
            }
            var restored = Options();
            restored.RestoreSnapshotPath = path;
            await using var second = await RunningServer.Start(restored);
            using var after = await second.Client.PostAsJsonAsync("/commands", Request());
            Assert.Equal(HttpStatusCode.Accepted, after.StatusCode);
            Assert.Contains("position=[1,2]", await second.NextLog());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void P5Probe_ScopeFailure()
    {
        using var ambient = IoCTestScope.Enter();
        var original = App.Ioc.Resolve<object>("IoC.Scope.Current");
        var scopes = new GameScopeFactory(() => throw new InvalidOperationException("setup"));
        Assert.Equal("setup", Assert.Throws<InvalidOperationException>(() => scopes.Create()).Message);
        Assert.Same(original, App.Ioc.Resolve<object>("IoC.Scope.Current"));
    }

    [Fact]
    public void P5Probe_Angle()
    {
        Assert.Throws<NotImplementedException>(() => new Angle([1, 360]).GetHashCode());
        Assert.False(new Angle([-1, 360]).Equals(new Angle([359, 360])));
        Assert.Throws<DivideByZeroException>(() => new Angle([0, 0]).Equals(new Angle([0, 0])));
        var v = ShipHeadingMath.AlongHeading(new NVector(1, 1), new Angle([0, 360]));
        Assert.Equal(new NVector(1, 0), v);
    }
}

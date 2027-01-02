// The session recovery cases are covered by SessionRecoveryTests.
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public void P5Probe_ScopeFailure()
    {
        using var ambient = IoCTestScope.Enter();
        var original = App.Ioc.Resolve<object>("IoC.Scope.Current");
        var scopes = new GameScopeFactory(() => throw new InvalidOperationException("setup"));
        Assert.Equal("setup", Assert.Throws<InvalidOperationException>(() => scopes.Create()).Message);
        Assert.Same(original, App.Ioc.Resolve<object>("IoC.Scope.Current"));
    }
}

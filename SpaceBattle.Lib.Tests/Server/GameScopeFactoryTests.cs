using App;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests.Server;

[Collection(IoCTestCollection.Name)]
public sealed class GameScopeFactoryTests
{
    private const string Key = "GameScopeFactoryTests.Dependency";

    private static void Register(object value) =>
        Ioc.Resolve<App.ICommand>("IoC.Register", Key, (Func<object[], object>)(_ => value)).Execute();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_IsolatesRegistrationAndRestoresCallerScope(bool registrationFails)
    {
        using var caller = IoCTestScope.Enter();
        var previous = Ioc.Resolve<object>("IoC.Scope.Current");
        var callerValue = new object();
        Register(callerValue);

        var gameValue = new object();
        var failure = new InvalidOperationException("Registration failed.");
        object? registrationScope = null;
        var factory = new GameScopeFactory(() =>
        {
            registrationScope = Ioc.Resolve<object>("IoC.Scope.Current");
            Assert.NotSame(previous, registrationScope);
            Register(gameValue);
            Assert.Same(gameValue, Ioc.Resolve<object>(Key));
            if (registrationFails) throw failure;
        });

        if (registrationFails)
        {
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => factory.Create()));
        }
        else
        {
            var gameScope = factory.Create();
            Assert.Same(registrationScope, gameScope);
        }

        Assert.Same(previous, Ioc.Resolve<object>("IoC.Scope.Current"));
        Assert.Same(callerValue, Ioc.Resolve<object>(Key));
    }
}

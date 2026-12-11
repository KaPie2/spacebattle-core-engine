using App;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public class RegisterDependencyCommandInjectableCommandTests : IDisposable
{
    private readonly IoCTestScope _scope;

    public RegisterDependencyCommandInjectableCommandTests()
    {
        _scope = IoCTestScope.Enter();
    }

    [Fact]
    public void RegisterDependencyCommandInjectableCommand_DependencyResolves()
    {
        var registerCommand = new RegisterDependencyCommandInjectableCommand();

        registerCommand.Execute();

        var exception1 = Record.Exception(() => Ioc.Resolve<ICommand>("Commands.CommandInjectable"));
        var exception2 = Record.Exception(() => Ioc.Resolve<ICommandInjectable>("Commands.CommandInjectable"));
        var exception3 = Record.Exception(() => Ioc.Resolve<CommandInjectableCommand>("Commands.CommandInjectable"));

        Assert.Null(exception1);
        Assert.Null(exception2);
        Assert.Null(exception3);
    }

    public void Dispose() => _scope.Dispose();
}

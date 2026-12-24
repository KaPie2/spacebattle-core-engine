using App;
using Moq;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public class RegisterIoCDependencySendCommandTests : IDisposable
{
    private readonly IoCTestScope _scope;

    public RegisterIoCDependencySendCommandTests()
    {
        _scope = IoCTestScope.Enter();
    }

    [Fact]
    public void RegisterIoCDependencySendCommand_DependencyResolves()
    {
        var registerCommand = new RegisterIoCDependencySendCommand();
        registerCommand.Execute();

        var mockCommand = new Mock<ICommand>();
        var mockReceiver = new Mock<ICommandReceiver>();

        var resolvedCommand = Ioc.Resolve<ICommand>("Commands.Send", mockCommand.Object, mockReceiver.Object);

        Assert.IsType<SendCommand>(resolvedCommand);
    }

    public void Dispose() => _scope.Dispose();
}

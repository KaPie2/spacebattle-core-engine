using App;
using Moq;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public class RegisterIoCDependencyActionsStopTests : IDisposable
{
    private readonly IoCTestScope _scope;

    public RegisterIoCDependencyActionsStopTests()
    {
        _scope = IoCTestScope.Enter();

        var mockReceiver = new Mock<ICommandReceiver>();
        Ioc.Resolve<App.ICommand>("IoC.Register", "Game.CommandReceiver",
            (object[] _) => mockReceiver.Object).Execute();

        Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.Move",
            (object[] args) => new Mock<ICommand>().Object).Execute();

        Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.Send",
            (object[] args) =>
            {
                var cmd = (ICommand)args[0];
                var rec = (ICommandReceiver)args[1];
                return new SendCommand(cmd, rec);
            }).Execute();
    }

    [Fact]
    public void RegisterIoCDependencyActionsStop_DependencyResolves()
    {
        var registerCommand = new RegisterIoCDependencyActionsStop();
        registerCommand.Execute();

        var mockInjectable = new Mock<ICommandInjectable>();

        var order = new Dictionary<string, object>
        {
            { "operation", "Move" },
            { "obj", mockInjectable.Object }
        };

        var command = Ioc.Resolve<ICommand>("Actions.Stop", order);

        Assert.NotNull(command);
        Assert.IsType<StopCommand>(command);
    }

    [Fact]
    public void StopCommand_ExecutesInConstantTime_ByInjectingEmptyCommand()
    {
        var mockInjectable = new Mock<ICommandInjectable>();
        var stopCommand = new StopCommand(mockInjectable.Object);

        // Act
        stopCommand.Execute();

        // Assert
        mockInjectable.Verify(i => i.Inject(It.IsAny<EmptyCommand>()), Times.Once);
    }

    [Fact]
    public void StopByDescriptorIsRepeatableAndMissingTargetIsRejected()
    {
        new RegisterIoCDependencyActionsStop().Execute();
        var target = new Mock<ICommandInjectable>();
        var order = new Dictionary<string, object> { ["descriptor"] = target.Object };
        var stop = Ioc.Resolve<ICommand>("Actions.Stop", order);
        stop.Execute();
        stop.Execute();
        target.Verify(t => t.Inject(It.IsAny<EmptyCommand>()), Times.Exactly(2));
        Assert.Throws<ArgumentNullException>(() => new StopCommand(null!));
        Assert.Throws<KeyNotFoundException>(() =>
            Ioc.Resolve<ICommand>("Actions.Stop", new Dictionary<string, object>()));
    }

    public void Dispose() => _scope.Dispose();
}

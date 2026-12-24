using Moq;
using App;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public class RegisterIoCDependencyMacroCommandTests : IDisposable
{
    private readonly IoCTestScope _scope;

    public RegisterIoCDependencyMacroCommandTests()
    {
        _scope = IoCTestScope.Enter();
    }

    [Fact]
    public void RegisterMacroCommand_ResolvesDependency()
    {
        // Arrange
        var cmd1 = new Mock<ICommand>();
        var cmd2 = new Mock<ICommand>();
        var commands = new ICommand[] { cmd1.Object, cmd2.Object };

        // Act
        var registerCommand = new RegisterIoCDependencyMacroCommand();
        registerCommand.Execute();
        var macro = Ioc.Resolve<ICommand>("Commands.Macro", (object)commands);

        // Assert
        Assert.NotNull(macro);
        macro.Execute();

        cmd1.Verify(c => c.Execute(), Times.Once);
        cmd2.Verify(c => c.Execute(), Times.Once);
    }

    public void Dispose() => _scope.Dispose();
}

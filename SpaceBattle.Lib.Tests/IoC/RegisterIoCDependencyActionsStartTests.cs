using System.Collections.Concurrent;
using App;
using App.Scopes;
using Moq;

namespace SpaceBattle.Lib.Tests;

public class RegisterIoCDependencyActionsStartTests : IDisposable
{
    private readonly BlockingCollection<ICommand> _queue = new();
    private readonly Mock<ICommand> _moveCommand = new();

    public RegisterIoCDependencyActionsStartTests()
    {
        new InitCommand().Execute();
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
        var testScope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", testScope).Execute();

        var receiverMock = new Mock<ICommandReceiver>();
        receiverMock.Setup(r => r.Receive(It.IsAny<ICommand>())).Callback<ICommand>(_queue.Add);

        Ioc.Resolve<App.ICommand>("IoC.Register", "Game.CommandReceiver",
            (object[] _) => receiverMock.Object).Execute();

        Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.Move",
            (object[] _) => _moveCommand.Object).Execute();

        Ioc.Resolve<App.ICommand>("IoC.Register", "Commands.Send",
            (object[] args) =>
            {
                var cmd = (ICommand)args[0];
                var rec = (ICommandReceiver)args[1];
                return new SendCommand(cmd, rec);
            }).Execute();
    }

    public void Dispose()
    {
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    [Fact]
    public void RegisterIoCDependencyActionsStart_DependencyResolves()
    {
        var registerCommand = new RegisterIoCDependencyActionsStart();
        registerCommand.Execute();

        var order = new Dictionary<string, object>
        {
            { "operation", "Move" },
            { "obj", new object() }
        };

        var command = Ioc.Resolve<ICommand>("Actions.Start", order);

        Assert.NotNull(command);
        Assert.IsType<SendCommand>(command);
        Assert.True(order.TryGetValue("descriptor", out var descriptor));
        Assert.IsAssignableFrom<ICommandInjectable>(descriptor);
    }

    [Fact]
    public void ActionsStartAndStop_RepeatsActionUntilStoppedByDescriptor_WithoutStoppingQueue()
    {
        new RegisterIoCDependencyActionsStart().Execute();
        new RegisterIoCDependencyActionsStop().Execute();

        var order = new Dictionary<string, object>
        {
            { "operation", "Move" },
            { "obj", new object() },
            { "actionId", "ship-1.move" }
        };

        Ioc.Resolve<ICommand>("Actions.Start", order).Execute();

        // Выполняем 3 шага длительного действия
        for (int i = 0; i < 3; i++)
        {
            Assert.True(_queue.TryTake(out var step));
            step.Execute();
        }
        _moveCommand.Verify(m => m.Execute(), Times.Exactly(3));
        Assert.Single(_queue); // следующий шаг уже стоит в очереди

        // Останавливаем действие по адресуемому actionId (очередь не сканируется)
        Ioc.Resolve<ICommand>("Actions.Stop", new Dictionary<string, object> { ["actionId"] = "ship-1.move" }).Execute();

        // Повторный stop безопасен по контракту
        Ioc.Resolve<ICommand>("Actions.Stop", new Dictionary<string, object> { ["actionId"] = "ship-1.move" }).Execute();

        // Оставшийся элемент выполняет EmptyCommand и не перезапускает цикл
        Assert.True(_queue.TryTake(out var stoppedStep));
        stoppedStep.Execute();
        _moveCommand.Verify(m => m.Execute(), Times.Exactly(3));
        Assert.Empty(_queue);

        // Другие команды в очереди продолжают приниматься и выполняться отдельно от остановки действия
        var unrelatedExecuted = false;
        var receiver = Ioc.Resolve<ICommandReceiver>("Game.CommandReceiver");
        receiver.Receive(new InlineCommand(() => unrelatedExecuted = true));
        Assert.True(_queue.TryTake(out var otherCmd));
        otherCmd.Execute();
        Assert.True(unrelatedExecuted);
    }

    private sealed class InlineCommand(Action action) : ICommand
    {
        public void Execute() => action();
    }
}

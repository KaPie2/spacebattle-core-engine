using System.Collections.Concurrent;
using App;
using Moq;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public class ThreadStopCommandsTests
{
    private static Func<ICommand, Exception, ICommand> DefaultHandler => (_, _) => new EmptyCommand();

    [Fact]
    public void HardStopCommand_StopsThreadImmediately()
    {
        // T3.3: HardStopCommand_StopsThreadImmediately (проверка игнорирования оставшейся очереди)
        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler);
        var executedCount = 0;

        var slowCommand = new Mock<ICommand>();
        slowCommand.Setup(c => c.Execute()).Callback(() =>
        {
            Interlocked.Increment(ref executedCount);
            Thread.Sleep(60);
        });

        for (int i = 0; i < 5; i++)
        {
            queue.Add(slowCommand.Object);
        }

        thread.Start();
        Thread.Sleep(20);

        var hardStop = new HardStopCommand(thread);
        hardStop.Execute();
        thread.Join();

        // Поток остановлен немедленно, не дожидаясь всех элементов очереди
        Assert.True(executedCount < 5);
    }

    [Fact]
    public void SoftStopCommand_DrainsAllQueueItems_BeforeThreadExits()
    {
        // T3.4: SoftStopCommand_DrainsAllQueueItems_BeforeThreadExits (проверка 100% доработки задач)
        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler);
        var executedCount = 0;

        for (int i = 0; i < 10; i++)
        {
            var cmd = new Mock<ICommand>();
            cmd.Setup(c => c.Execute()).Callback(() => Interlocked.Increment(ref executedCount));
            queue.Add(cmd.Object);
        }

        thread.Start();

        var softStop = new SoftStopCommand(thread);
        softStop.Execute();
        thread.Join();

        // 100% задач очереди доработано до завершения потока
        Assert.Equal(10, executedCount);
        Assert.Empty(queue);
    }

    [Fact]
    public void SoftStopCommand_HandlesCommandExceptionAndDrainsRemainingQueue_WhenHandlerProvided()
    {
        var queue = new BlockingCollection<ICommand>();
        var handledBySoftStop = false;
        var secondExecuted = false;
        Func<ICommand, Exception, ICommand> softStopHandler = (_, _) => new ActionCommand(() => handledBySoftStop = true);
        var thread = new GameThread(queue, DefaultHandler);

        var failingCmd = new Mock<ICommand>();
        failingCmd.Setup(c => c.Execute()).Throws(new InvalidOperationException("boom"));
        queue.Add(new SoftStopCommand(thread, softStopHandler));
        queue.Add(failingCmd.Object);
        queue.Add(new ActionCommand(() => secondExecuted = true));

        thread.Start();
        thread.Join();

        Assert.True(handledBySoftStop);
        Assert.True(secondExecuted);
        Assert.Empty(queue);
    }

    [Fact]
    public void SoftStopCommand_WhenQueueIsEmpty_StopsThreadImmediately()
    {
        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler);

        thread.Start();

        var softStop = new SoftStopCommand(thread);
        softStop.Execute();
        thread.Join();

        Assert.Empty(queue);
    }

    [Fact]
    public void HardStopCommand_ThrowsArgumentNullException_WhenThreadIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new HardStopCommand(null!));
    }

    [Fact]
    public void SoftStopCommand_ThrowsArgumentNullException_WhenThreadIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new SoftStopCommand(null!));
    }

    [Fact]
    public void GameThread_ThrowsArgumentNullException_WhenQueueIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new GameThread(null!, DefaultHandler));
    }

    [Fact]
    public void GameThread_SetStrategy_ThrowsArgumentNullException_WhenStrategyIsNull()
    {
        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler);
        Assert.Throws<ArgumentNullException>(() => thread.SetStrategy(null!));
    }

    [Fact]
    public void GameThread_WithInitialScope_ExecutesScopeSetCommand()
    {
        new App.Scopes.InitCommand().Execute();
        var scope = Ioc.Resolve<object>("IoC.Scope.Create");

        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler, scope);

        var executed = false;
        var cmd = new Mock<ICommand>();
        cmd.Setup(c => c.Execute()).Callback(() =>
        {
            var currentScope = Ioc.Resolve<object>("IoC.Scope.Current");
            Assert.Same(scope, currentScope);
            executed = true;
        });

        queue.Add(cmd.Object);
        thread.Start();

        var softStop = new SoftStopCommand(thread);
        softStop.Execute();
        thread.Join();

        Assert.True(executed);
    }

    [Fact]
    public void GameThread_CatchBlock_DispatchesToExceptionHandler()
    {
        new App.Scopes.InitCommand().Execute();
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
        var scope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope).Execute();

        try
        {
            var handlerExecuted = false;
            var handlerCommand = new Mock<ICommand>();
            handlerCommand.Setup(h => h.Execute()).Callback(() => handlerExecuted = true);

            var queue = new BlockingCollection<ICommand>();
            var thread = new GameThread(queue, (cmd, ex) => handlerCommand.Object, scope);

            var failingCommand = new Mock<ICommand>();
            failingCommand.Setup(c => c.Execute()).Throws(new InvalidOperationException("Test exception"));

            queue.Add(failingCommand.Object);
            thread.Start();

            // Даем время на выполнение сбойной команды и диспетчеризацию исключения
            Thread.Sleep(80);

            thread.StopImmediately();
            thread.Join();

            Assert.True(handlerExecuted);
        }
        finally
        {
            Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
        }
    }

    [Fact]
    public void GameThread_Receive_AddsCommandToQueue()
    {
        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler);
        var cmd = new Mock<ICommand>();

        thread.Receive(cmd.Object);

        Assert.Single(queue);
        Assert.Same(cmd.Object, queue.Take());
    }

    [Fact]
    public void GameThread_Receive_ThrowsArgumentNullException_WhenCommandIsNull()
    {
        var queue = new BlockingCollection<ICommand>();
        var thread = new GameThread(queue, DefaultHandler);

        Assert.Throws<ArgumentNullException>(() => thread.Receive(null!));
    }

    [Fact]
    public void GameThread_ThrowsArgumentNullException_WhenExceptionHandlerIsNull()
    {
        var queue = new BlockingCollection<ICommand>();
        Assert.Throws<ArgumentNullException>(() => new GameThread(queue, null!));
    }

    [Fact]
    public void GameThread_WithCustomExceptionHandler_ExecutesHandler()
    {
        var queue = new BlockingCollection<ICommand>();
        var handlerCalled = false;
        var handlerCmd = new Mock<ICommand>();
        handlerCmd.Setup(c => c.Execute()).Callback(() => handlerCalled = true);

        var thread = new GameThread(queue, (cmd, ex) => handlerCmd.Object);

        var failingCmd = new Mock<ICommand>();
        failingCmd.Setup(c => c.Execute()).Throws(new Exception("test"));

        thread.Receive(failingCmd.Object);
        thread.Start();

        Thread.Sleep(80);
        thread.StopImmediately();
        thread.Join();

        Assert.True(handlerCalled);
    }

    [Fact]
    public void RegisterIoCDependencyThreadStopCommands_RegistersSuccessfully()
    {
        new App.Scopes.InitCommand().Execute();
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
        var scope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope).Execute();

        try
        {
            new RegisterIoCDependencyThreadStopCommands().Execute();

            var queue = new BlockingCollection<ICommand>();
            var thread = new GameThread(queue, DefaultHandler);

            var hardStop = Ioc.Resolve<ICommand>("Commands.HardStop", thread);
            Assert.IsType<HardStopCommand>(hardStop);

            var softStop = Ioc.Resolve<ICommand>("Commands.SoftStop", thread);
            Assert.IsType<SoftStopCommand>(softStop);

            var softStopWithHandler = Ioc.Resolve<ICommand>("Commands.SoftStop", thread, DefaultHandler);
            Assert.IsType<SoftStopCommand>(softStopWithHandler);
        }
        finally
        {
            Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
        }
    }
}

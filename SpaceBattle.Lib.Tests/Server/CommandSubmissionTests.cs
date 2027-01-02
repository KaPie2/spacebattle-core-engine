using SpaceBattle.Lib;
using System.Text.Json;
using Moq;
using SpaceBattle.Lib.Server;
//using SpaceBattle.Lib.Threading;

namespace SpaceBattle.Lib.Tests.Server;

public sealed class CommandSubmissionTests
{
    private static CommandRequestDto Request(string gameId = "game-1", long generation = 1) =>
        new(gameId, "Move", JsonDocument.Parse("{}").RootElement, generation, "cmd-1");

    [Fact]
    public void MissingDependenciesFailBeforeAnyRequest()
    {
        var validator = new CommandRequestValidator();
        var factory = Mock.Of<IGameCommandFactory>();
        var registry = Mock.Of<IGameReceiverRegistry>();
        Assert.Throws<ArgumentNullException>("validator", () => new CommandSubmissionService(null!, factory, registry));
        Assert.Throws<ArgumentNullException>("factory", () => new CommandSubmissionService(validator, null!, registry));
        Assert.Throws<ArgumentNullException>("registry", () => new CommandSubmissionService(validator, factory, null!));

        var channels = Mock.Of<ICommandResultChannels>();
        static ICommand Handler(ICommand command, Exception _) => command;
        Assert.Throws<ArgumentNullException>("channels", () => new CommandResultTracking(null!, Handler, _ => { }));
        Assert.Throws<ArgumentNullException>("handler", () => new CommandResultTracking(channels, null!, _ => { }));
        Assert.Throws<ArgumentNullException>("logHandlerFailure", () => new CommandResultTracking(channels, Handler, null!));
    }

    [Fact]
    public void BlankCommandRejectedBeforeRouting()
    {
        var service = new CommandSubmissionService(new CommandRequestValidator(),
            new Mock<IGameCommandFactory>(MockBehavior.Strict).Object, new Mock<IGameReceiverRegistry>(MockBehavior.Strict).Object);
        var result = service.Submit(Request() with { Command = " " });
        Assert.False(result.Accepted);
        Assert.Equal("cmd-1", result.CommandId);
        Assert.Equal("Command is required.", result.Reason);
    }

    [Fact]
    public void ValidatorRejectsMissingGame()
    {
        var result = new CommandRequestValidator().Validate(Request(""));
        Assert.Equal("GameId is required.", result);
    }

    [Fact]
    public void SubmitSendsFactoryCommandToSelectedGame()
    {
        var command = new Mock<ICommand>().Object;
        var receiver = new Mock<ICommandReceiver>();
        var factory = new Mock<IGameCommandFactory>();
        var registry = new Mock<IGameReceiverRegistry>();
        factory.Setup(x => x.Create(It.IsAny<CommandRequestDto>())).Returns(command);
        registry.Setup(x => x.TryGet("game-1", out It.Ref<ICommandReceiver>.IsAny)).Returns((string _, out ICommandReceiver value) => { value = receiver.Object; return true; });

        var response = new CommandSubmissionService(new CommandRequestValidator(), factory.Object, registry.Object).Submit(Request());

        Assert.True(response.Accepted);
        receiver.Verify(x => x.Receive(command), Times.Once);
    }

    [Fact]
    public void SubmitRejectsUnknownGame()
    {
        var registry = new Mock<IGameReceiverRegistry>();
        registry.Setup(x => x.TryGet(It.IsAny<string>(), out It.Ref<ICommandReceiver>.IsAny)).Returns(false);
        var service = new CommandSubmissionService(new CommandRequestValidator(), Mock.Of<IGameCommandFactory>(), registry.Object);

        var response = service.Submit(Request());

        Assert.False(response.Accepted);
        Assert.Equal("Unknown game.", response.Reason);
    }
}




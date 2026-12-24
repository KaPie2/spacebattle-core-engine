using System.Net.WebSockets;
using System.Text.Json;
using Moq;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed class CommandResultTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static CommandResultDto Result(string id = "one") => new("game", 0, id, "succeeded");

    [Fact]
    public async Task ReservationsCoverPendingQueuedAndSendingResults_AndDisposeDoesNotReleasePublishedSlot()
    {
        var registry = new ResultChannelRegistry(capacity: 1);
        var channel = registry.Open();
        using var first = registry.Reserve(channel.Id);
        AssertFull(registry, channel);
        first.Publish(Result());
        first.Publish(Result("duplicate"));
        first.Dispose();
        AssertFull(registry, channel);
        Assert.Equal("one", (await channel.Messages.ReadAsync()).CommandId);
        AssertFull(registry, channel); // Dequeued, but still being sent.
        channel.ReleaseSent();
        using var next = registry.Reserve(channel.Id);
        next.Dispose();
        next.Dispose();
        using var last = registry.Reserve(channel.Id);
        AssertFull(registry, channel);
        registry.Finish(channel);
        last.Publish(Result()); // A disconnected recipient cannot fail the worker.
        Assert.False(channel.Messages.TryRead(out _));
        await registry.DrainAsync(Deadline);
    }

    [Fact]
    public void SubmissionReleasesReservationOnReceiverFailure_AndAllowsCompletionBeforeSubmitReturns()
    {
        var channels = new ResultChannelRegistry(capacity: 1);
        var channel = channels.Open();
        var receiver = new Mock<ICommandReceiver>();
        var games = new Mock<IGameReceiverRegistry>();
        games.Setup(x => x.TryGet("game", out It.Ref<ICommandReceiver>.IsAny))
            .Returns((string _, out ICommandReceiver value) => { value = receiver.Object; return true; });
        var command = new Mock<ICommand>();
        var factory = new Mock<IGameCommandFactory>();
        factory.Setup(x => x.Create(It.IsAny<CommandRequestDto>())).Returns(command.Object);
        var service = new CommandSubmissionService(new CommandRequestValidator(), factory.Object, games.Object,
            new CommandResultTracking(channels, (_, _) => throw new Exception("Unexpected handler"), _ => { }));
        var request = new CommandRequestDto("game", "command", JsonSerializer.SerializeToElement(new { }), 0, "id", channel.Id);
        receiver.Setup(x => x.Receive(It.IsAny<ICommand>())).Throws(new InvalidOperationException(SubmissionReasons.QueueFull));
        Assert.False(service.Submit(request).Accepted);
        command.Verify(x => x.Execute(), Times.Never);
        receiver.Setup(x => x.Receive(It.IsAny<ICommand>())).Callback<ICommand>(value =>
        {
            value.Execute();
            Assert.True(channel.Messages.TryRead(out var result));
            Assert.Equal("id", result.CommandId);
            Assert.Equal("succeeded", result.Status);
            channel.ReleaseSent();
        });
        Assert.True(service.Submit(request).Accepted);
        Assert.True(service.Submit(request).Accepted); // Correlation is deliberately not deduplication.
        command.Verify(x => x.Execute(), Times.Exactly(2));
        channels.Finish(channel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailingReactionFactoryAndDiagnosticLogger_ProduceOneTerminalFailure(bool loggerThrows)
    {
        var channels = new ResultChannelRegistry();
        var channel = channels.Open();
        int calls = 0;
        var command = new Mock<ICommand>();
        command.Setup(x => x.Execute()).Throws(new InvalidOperationException("original"));
        var tracking = new CommandResultTracking(channels, (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("reaction");
        }, error =>
        {
            Assert.IsType<AggregateException>(error);
            if (loggerThrows) throw new InvalidOperationException("logger");
        });
        var request = new CommandRequestDto("game", "command", default, 0, "id", channel.Id);
        tracking.Track(command.Object, request, channels.Reserve(channel.Id)).Execute();
        var result = await channel.Messages.ReadAsync();
        Assert.Equal("error_handler_failed", result.Error!.Code);
        Assert.Equal(1, calls);
        Assert.False(channel.Messages.TryRead(out _));
        channels.Finish(channel);
    }

    [Fact]
    public async Task SlowSend_HoldsItsReservation_ThenTimesOutWithoutAffectingOtherChannels()
    {
        var registry = new ResultChannelRegistry(capacity: 1);
        var slow = registry.Open();
        using var socket = new StalledSocket();
        var session = new ResultWebSocketSession(registry, TimeSpan.FromMilliseconds(500));
        var running = session.RunAsync(socket, slow, CancellationToken.None);
        registry.Reserve(slow.Id).Publish(Result());
        await socket.ResultSendEntered.Task.WaitAsync(Deadline);
        AssertFull(registry, slow);
        var other = registry.Open();
        registry.Reserve(other.Id).Publish(Result("other"));
        Assert.Equal("other", (await other.Messages.ReadAsync()).CommandId);
        registry.Finish(other);
        await running.WaitAsync(Deadline);
        Assert.Equal(WebSocketState.Aborted, socket.State);
        Assert.Equal(SubmissionReasons.ResultChannelUnavailable,
            Assert.Throws<InvalidOperationException>(() => registry.Reserve(slow.Id)).Message);
        await registry.DrainAsync(Deadline);
    }

    [Fact]
    public async Task ShutdownDeadlineAbortsAStalledSender_AndWaitsForSessionExit()
    {
        var registry = new ResultChannelRegistry();
        var channel = registry.Open();
        using var socket = new StalledSocket();
        var running = new ResultWebSocketSession(registry, TimeSpan.FromSeconds(30))
            .RunAsync(socket, channel, CancellationToken.None);
        registry.Reserve(channel.Id).Publish(Result());
        await socket.ResultSendEntered.Task.WaitAsync(Deadline);
        registry.StopAccepting();
        Assert.Equal(SubmissionReasons.ServerStopped,
            Assert.Throws<InvalidOperationException>(() => registry.Open()).Message);
        Assert.Throws<InvalidOperationException>(() => registry.Reserve(channel.Id));
        await registry.DrainAsync(TimeSpan.FromMilliseconds(50)).WaitAsync(Deadline);
        await running.WaitAsync(Deadline);
        Assert.Equal(WebSocketState.Aborted, socket.State);
    }

    [Fact]
    public async Task CloseRacingReservationAndPublication_DoesNotLeakOrFailPublication()
    {
        var registry = new ResultChannelRegistry(maxConnections: 1, capacity: 1);
        for (int i = 0; i < 50; i++)
        {
            var channel = registry.Open();
            using var start = new Barrier(2);
            var producer = Task.Run(() =>
            {
                start.SignalAndWait(Deadline);
                ICommandResultReservation reservation;
                try { reservation = registry.Reserve(channel.Id); }
                catch (InvalidOperationException error)
                {
                    Assert.Equal(SubmissionReasons.ResultChannelUnavailable, error.Message);
                    return;
                }
                reservation.Publish(Result());
                reservation.Dispose();
            });
            start.SignalAndWait(Deadline);
            registry.Finish(channel);
            await producer.WaitAsync(Deadline);
        }
        await registry.DrainAsync(Deadline);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    public void InvalidResultConfigurationFailsBeforeStartup(int connections, int capacity, int timeout)
    {
        var options = new GameServerOptions
        {
            MaxResultConnections = connections,
            ResultCapacity = capacity,
            ResultSendTimeoutMilliseconds = timeout
        };
        Assert.Throws<ArgumentException>(options.Validate);
    }

    private static void AssertFull(ResultChannelRegistry registry, ResultChannel channel) =>
        Assert.Equal(SubmissionReasons.ResultChannelFull,
            Assert.Throws<InvalidOperationException>(() => registry.Reserve(channel.Id)).Message);

    private sealed class StalledSocket : WebSocket
    {
        private WebSocketState _state = WebSocketState.Open;
        private int _sends;
        public TaskCompletionSource ResultSendEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => ResultWebSocketSession.Subprotocol;
        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() => Abort();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable");
        }
        public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _sends) == 1) return; // ready
            ResultSendEntered.TrySetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
        }
    }
}

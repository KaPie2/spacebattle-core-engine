using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using App;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public async Task WebSocketResults_CorrelateMovesAndKeepGamesIsolated(int workers, int executors)
    {
        var options = Options(workers);
        options.ExecutorsPerWorker = executors;
        await using var server = await RunningServer.Start(options);
        var (socket, channel) = await ConnectResults(server);
        using (socket)
        {
            using var first = await server.Client.PostAsJsonAsync("/commands", Request("game-1", "first") with { ResultChannelId = channel });
            using var second = await server.Client.PostAsJsonAsync("/commands", Request("game-2", "second") with { ResultChannelId = channel });
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
            var results = new[] { await ReadResult(socket), await ReadResult(socket) };
            Assert.Contains(results, result => result.CommandId == "first" && result.GameId == "game-1");
            Assert.Contains(results, result => result.CommandId == "second" && result.GameId == "game-2");
            Assert.All(results, result =>
            {
                Assert.Equal("succeeded", result.Status);
                Assert.Equal("commandResult", result.Type);
                Assert.Equal(1, result.Version);
                Assert.Equal(0, result.Generation);
                Assert.Null(result.Error);
            });
            await server.Runtime.StopAsync();
            Assert.Equal(new NVector(1, 2), server.ReadPosition("game-1"));
            Assert.Equal(new NVector(12, 11), server.ReadPosition("game-2"));
            await CloseResults(socket);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebSocketFailure_UsesOriginalCommandAndGameScope_AndDoesNotRehandleReaction(bool brokenReaction)
    {
        int reactions = 0;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Fail"] = _ => new TestCommand(() => throw new InvalidOperationException("private failure"))
        });
        await using var server = await RunningServer.Start(Options(1), factory, (command, error) =>
        {
            Assert.IsType<TestCommand>(command);
            Assert.Equal("private failure", error.Message);
            return new TestCommand(() =>
            {
                var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", "ship-1");
                Assert.Equal(new NVector(10, 10), obj["Position"]);
                Interlocked.Increment(ref reactions);
                if (brokenReaction) throw new InvalidOperationException("private handler failure");
            });
        });
        var (socket, channel) = await ConnectResults(server);
        using (socket)
        {
            foreach (var id in new[] { "failed-1", "failed-2" })
            {
                using var response = await server.Client.PostAsJsonAsync("/commands",
                    Request("game-2", id, "Fail") with { ResultChannelId = channel });
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                var result = await ReadResult(socket);
                Assert.Equal(id, result.CommandId);
                Assert.Equal("failed", result.Status);
                Assert.Equal(brokenReaction ? "error_handler_failed" : "execution_failed", result.Error!.Code);
                Assert.DoesNotContain("private", result.Error.Message);
            }
            await server.Runtime.StopAsync();
            Assert.Equal(2, reactions);
            await CloseResults(socket);
        }
    }

    [Fact]
    public async Task WebSocketChannelFull_RejectsBeforeExecution_AndDisconnectDoesNotCancelAcceptedWork()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executed = 0;
        var options = Options(1);
        options.ResultCapacity = 1;
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.TrySetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException();
                Interlocked.Increment(ref executed);
            })
        });
        await using var server = await RunningServer.Start(options, factory);
        try
        {
            var (socket, channel) = await ConnectResults(server);
            using (socket)
            {
                var request = Request(id: "first", command: "Block") with { ResultChannelId = channel };
                using var first = await server.Client.PostAsJsonAsync("/commands", request);
                Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
                await entered.Task.WaitAsync(Timeout);
                using var full = await server.Client.PostAsJsonAsync("/commands", request with { CommandId = "full" });
                Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
                Assert.Equal(SubmissionReasons.ResultChannelFull,
                    (await full.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>())!.Reason);
                await CloseResults(socket);
                using var closed = await server.Client.PostAsJsonAsync("/commands", request with { CommandId = "closed" });
                Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
                var (reconnected, newChannel) = await ConnectResults(server);
                using (reconnected)
                {
                    Assert.NotEqual(channel, newChannel);
                    release.Set();
                    using var next = await server.Client.PostAsJsonAsync("/commands", request with
                    {
                        CommandId = "new",
                        ResultChannelId = newChannel
                    });
                    Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
                    Assert.Equal("new", (await ReadResult(reconnected)).CommandId);
                    await server.Runtime.StopAsync();
                    Assert.Equal(2, executed);
                    await CloseResults(reconnected);
                }
            }
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task WebSocketShutdown_DrainsAcceptedCommandBeforeClosingSocketAndWorkers()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new RegisteredGameCommandFactory(new Dictionary<string, Func<CommandRequestDto, ICommand>>
        {
            ["Block"] = _ => new TestCommand(() =>
            {
                entered.TrySetResult();
                if (!release.Wait(Timeout)) throw new TimeoutException();
            })
        });
        await using var server = await RunningServer.Start(Options(1), factory);
        var (socket, channel) = await ConnectResults(server);
        using (socket)
        {
            try
            {
                using var accepted = await server.Client.PostAsJsonAsync("/commands",
                    Request(id: "last", command: "Block") with { ResultChannelId = channel });
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                await entered.Task.WaitAsync(Timeout);
                var stopping = server.App.StopAsync();
                Assert.False(stopping.IsCompleted);
                Assert.Throws<InvalidOperationException>(() => server.Results.Open());
                release.Set();
                Assert.Equal("last", (await ReadResult(socket)).CommandId);
                using var deadline = new CancellationTokenSource(Timeout);
                var close = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[128]), deadline.Token);
                Assert.Equal(WebSocketMessageType.Close, close.MessageType);
                Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, close.CloseStatus);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", deadline.Token);
                await stopping.WaitAsync(Timeout);
                Assert.Equal(0, server.Runtime.RunningWorkerCount);
            }
            finally { release.Set(); }
        }
    }

    [Fact]
    public async Task WebSocketRejectsMissingProtocol_ConnectionOverflow_AndApplicationMessages()
    {
        var options = Options();
        options.MaxResultConnections = 1;
        await using var server = await RunningServer.Start(options);
        using var plain = await server.Client.GetAsync("/ws/results");
        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
        using var invalid = new ClientWebSocket();
        await Assert.ThrowsAsync<WebSocketException>(() => invalid.ConnectAsync(WebSocketUri(server), CancellationToken.None));
        var (socket, _) = await ConnectResults(server);
        using (socket)
        {
            using var overflow = new ClientWebSocket();
            overflow.Options.AddSubProtocol(ResultWebSocketSession.Subprotocol);
            var exception = await Assert.ThrowsAsync<WebSocketException>(() => overflow.ConnectAsync(WebSocketUri(server), CancellationToken.None));
            Assert.Contains("429", exception.Message);
            using var deadline = new CancellationTokenSource(Timeout);
            await socket.SendAsync(new ArraySegment<byte>([1]), WebSocketMessageType.Binary, false, deadline.Token);
            var close = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[128]), deadline.Token);
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, close.CloseStatus);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", deadline.Token);
        }
    }

    [Fact]
    public async Task WebSocketRejections_DoNotPublishResultsOrConsumeChannelCapacity()
    {
        var options = Options();
        options.ResultCapacity = 1;
        await using var server = await RunningServer.Start(options);
        var (socket, channel) = await ConnectResults(server);
        using (socket)
        {
            var valid = Request(id: "valid") with { ResultChannelId = channel };
            var cases = new (CommandRequestDto Request, HttpStatusCode Status)[]
            {
                (valid with { CommandId = null }, HttpStatusCode.BadRequest),
                (valid with { CommandId = " " }, HttpStatusCode.BadRequest),
                (valid with { CommandId = new string('x', 129) }, HttpStatusCode.BadRequest),
                (valid with { GameId = "missing" }, HttpStatusCode.NotFound),
                (valid with { Command = "missing" }, HttpStatusCode.BadRequest),
                (valid with { Arguments = JsonSerializer.SerializeToElement(new { }) }, HttpStatusCode.BadRequest),
                (valid with { Generation = 1 }, HttpStatusCode.Conflict),
                (valid with { ResultChannelId = "missing" }, HttpStatusCode.Conflict)
            };
            foreach (var item in cases)
            {
                using var response = await server.Client.PostAsJsonAsync("/commands", item.Request);
                Assert.Equal(item.Status, response.StatusCode);
            }
            using var accepted = await server.Client.PostAsJsonAsync("/commands", valid);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            Assert.Equal("valid", (await ReadResult(socket)).CommandId);
            await server.Runtime.StopAsync();
            // Receiving the frame can precede the sender releasing its slot.
            using var deadline = new CancellationTokenSource(Timeout);
            while (true)
            {
                using var stopped = await server.Client.PostAsJsonAsync("/commands", valid, deadline.Token);
                if (stopped.StatusCode == HttpStatusCode.ServiceUnavailable) break;
                Assert.Equal(HttpStatusCode.TooManyRequests, stopped.StatusCode);
                await Task.Delay(10, deadline.Token);
            }
            using var reserve = server.Results.Reserve(channel); // The rejected POST released its reservation.
            await CloseResults(socket);
        }
    }

    private static Uri WebSocketUri(RunningServer server) => new UriBuilder(server.Client.BaseAddress!)
    {
        Scheme = "ws",
        Path = "/ws/results"
    }.Uri;

    private static Task<(ClientWebSocket Socket, string Channel)> ConnectResults(RunningServer server) =>
        ConnectResults(WebSocketUri(server));

    internal static async Task<(ClientWebSocket Socket, string Channel)> ConnectResults(Uri address)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(ResultWebSocketSession.Subprotocol);
        try
        {
            using var deadline = new CancellationTokenSource(Timeout);
            await socket.ConnectAsync(address, deadline.Token);
            var ready = await ReadMessage(socket);
            Assert.Equal("ready", ready.GetProperty("type").GetString());
            Assert.Equal(1, ready.GetProperty("version").GetInt32());
            return (socket, ready.GetProperty("resultChannelId").GetString()!);
        }
        catch { socket.Dispose(); throw; }
    }

    private static async Task<JsonElement> ReadMessage(ClientWebSocket socket)
    {
        using var deadline = new CancellationTokenSource(Timeout);
        using var bytes = new MemoryStream();
        var buffer = new byte[1024];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), deadline.Token);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            bytes.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return JsonSerializer.Deserialize<JsonElement>(bytes.ToArray());
    }

    internal static async Task<CommandResultDto> ReadResult(ClientWebSocket socket)
    {
        var message = await ReadMessage(socket);
        Assert.Equal("commandResult", message.GetProperty("type").GetString());
        Assert.Equal(1, message.GetProperty("version").GetInt32());
        return message.Deserialize<CommandResultDto>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static async Task CloseResults(ClientWebSocket socket)
    {
        using var deadline = new CancellationTokenSource(Timeout);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", deadline.Token);
    }
}

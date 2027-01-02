using System.Net.WebSockets;
using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Server;

/// <summary>One sender and one receiver; neither runs on a game worker.</summary>
public sealed class ResultWebSocketSession(ResultChannelRegistry registry, TimeSpan sendTimeout)
{
    public const string Subprotocol = "spacebattle.results.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(WebSocket socket, ResultChannel channel, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var sending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var abortObserver = ObserveAbortAsync(channel.AbortRequested, lifetime);
        var sender = SendResultsAsync(socket, channel, sending.Token);
        var receiver = ReceiveAsync(socket, lifetime.Token);
        try
        {
            var first = await Task.WhenAny(sender, receiver);
            var closeStatus = first == receiver
                ? await CloseAfterReceiverAsync(receiver, sending, sender, channel)
                : await CloseAfterSenderAsync(sender);

            using var closing = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            closing.CancelAfter(sendTimeout);
            await (socket.State is WebSocketState.Open or WebSocketState.CloseReceived
                ? socket.CloseOutputAsync(closeStatus, "Result channel closed.", closing.Token)
                : Task.CompletedTask);
            await receiver.WaitAsync(closing.Token);
            await WaitForClientCloseAsync(socket, closing.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException)
        {
            // Disconnect/send timeout is a transport failure, never an execution failure.
        }
        finally
        {
            registry.Close(channel);
            lifetime.Cancel();
            Guard.When(socket.State is not WebSocketState.Closed and not WebSocketState.Aborted, socket.Abort);
            try { await Task.WhenAll(sender, receiver, abortObserver); }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException) { }
            finally { registry.Finish(channel); }
        }
    }

    private async Task<WebSocketCloseStatus> CloseAfterReceiverAsync(
        Task<WebSocketCloseStatus> receiver,
        CancellationTokenSource sending,
        Task sender,
        ResultChannel channel)
    {
        var closeStatus = await receiver;
        registry.Close(channel);
        sending.Cancel();
        try { await sender; }
        catch (OperationCanceledException) when (sending.IsCancellationRequested) { }
        return closeStatus;
    }

    private static async Task<WebSocketCloseStatus> CloseAfterSenderAsync(Task sender)
    {
        await sender;
        return WebSocketCloseStatus.EndpointUnavailable;
    }

    private static async Task ObserveAbortAsync(Task abortRequested, CancellationTokenSource lifetime)
    {
        try
        {
            await abortRequested.WaitAsync(lifetime.Token);
            lifetime.Cancel();
        }
        catch (OperationCanceledException) { }
    }

    private async Task SendResultsAsync(WebSocket socket, ResultChannel channel, CancellationToken cancellationToken)
    {
        await SendAsync(socket, new { type = "ready", version = 1, resultChannelId = channel.Id }, cancellationToken);
        await foreach (var result in channel.Messages.ReadAllAsync(cancellationToken))
        {
            await SendAsync(socket, result, cancellationToken);
            channel.ReleaseSent();
        }
    }

    private async Task SendAsync<T>(WebSocket socket, T message, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(sendTimeout);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeout.Token);
    }

    private static async Task<WebSocketCloseStatus> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        // No application messages are accepted, including fragmented or empty messages.
        var result = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[1]), cancellationToken);
        return result.MessageType == WebSocketMessageType.Close
            ? WebSocketCloseStatus.NormalClosure : WebSocketCloseStatus.PolicyViolation;
    }

    private static async Task WaitForClientCloseAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[128];
        var closed = false;
        while (socket.State == WebSocketState.CloseSent && !closed)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            closed = result.MessageType == WebSocketMessageType.Close;
        }
    }
}

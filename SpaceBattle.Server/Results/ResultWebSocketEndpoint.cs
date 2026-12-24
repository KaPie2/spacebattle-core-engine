using System.Net.WebSockets;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class ResultWebSocketEndpoint(ResultChannelRegistry registry, TimeSpan sendTimeout)
{
    public async Task Handle(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest ||
            !context.WebSockets.WebSocketRequestedProtocols.Contains(ResultWebSocketSession.Subprotocol))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        ResultChannel channel;
        try { channel = registry.Open(); }
        catch (InvalidOperationException error)
        {
            context.Response.StatusCode = error.Message == SubmissionReasons.ServerStopped
                ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status429TooManyRequests;
            return;
        }
        try
        {
            using var socket = await AcceptAsync(context);
            await new ResultWebSocketSession(registry, sendTimeout).RunAsync(socket, channel, context.RequestAborted);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException) { }
        finally { registry.Finish(channel); }
    }

    private async Task<WebSocket> AcceptAsync(HttpContext context)
    {
        // A stalled upgrade must not hold a connection slot or shutdown indefinitely.
        using var timeout = new CancellationTokenSource(sendTimeout);
        using var abort = timeout.Token.Register(context.Abort);
        return await context.WebSockets.AcceptWebSocketAsync(ResultWebSocketSession.Subprotocol);
    }
}

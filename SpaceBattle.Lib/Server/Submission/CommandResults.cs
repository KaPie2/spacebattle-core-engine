namespace SpaceBattle.Lib.Server;

public sealed record CommandResultErrorDto(string Code, string Message);
public sealed record CommandResultDto(string GameId, long Generation, string CommandId,
    string Status, CommandResultErrorDto? Error = null)
{
    public string Type => "commandResult";
    public int Version => 1;
}

public interface ICommandResultChannels
{
    // Throws InvalidOperationException with a submission reason when admission fails.
    ICommandResultReservation Reserve(string channelId);
}

public interface ICommandResultReservation : IDisposable
{
    // Nonblocking, nonthrowing publication. A disconnected recipient discards the result.
    // Dispose releases a reservation only if it has not been published.
    void Publish(CommandResultDto result);
}

/// <summary>Composes execution reporting without introducing transport types into the game.</summary>
public sealed class CommandResultTracking
{
    private readonly ICommandResultChannels _channels;
    private readonly Func<ICommand, Exception, ICommand> _handler;
    private readonly Action<Exception> _logHandlerFailure;

    public CommandResultTracking(ICommandResultChannels channels,
        Func<ICommand, Exception, ICommand> handler, Action<Exception> logHandlerFailure)
    {
        _channels = channels ?? throw new ArgumentNullException(nameof(channels));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logHandlerFailure = logHandlerFailure ?? throw new ArgumentNullException(nameof(logHandlerFailure));
    }

    public ICommandResultReservation Reserve(string channelId) => _channels.Reserve(channelId);

    public ICommand Track(ICommand inner, CommandRequestDto request, ICommandResultReservation reservation) =>
        new ReportingCommand(inner, request, reservation, _handler, _logHandlerFailure);

    private sealed class ReportingCommand(ICommand inner, CommandRequestDto request,
        ICommandResultReservation reservation, Func<ICommand, Exception, ICommand> handler,
        Action<Exception> logHandlerFailure) : ICommand
    {
        public void Execute()
        {
            CommandResultErrorDto? error = null;
            try { inner.Execute(); }
            catch (Exception exception)
            {
                error = new("execution_failed", "Command execution failed.");
                try { handler(inner, exception).Execute(); }
                catch (Exception handlerError)
                {
                    error = new("error_handler_failed", "Command error handling failed.");
                    // A broken reaction/logger must not re-enter the outer retry/error route.
                    try { logHandlerFailure(new AggregateException(exception, handlerError)); }
                    catch (Exception) { /* Terminal diagnostics are best effort. */ }
                }
            }
            reservation.Publish(new(request.GameId, request.Generation, request.CommandId!,
                error is null ? "succeeded" : "failed", error));
        }
    }
}

namespace SpaceBattle.Lib;

public class SoftStopCommand : ICommand
{
    private readonly GameThread _thread;
    private readonly Func<ICommand, Exception, ICommand>? _exceptionHandler;

    public SoftStopCommand(GameThread thread, Func<ICommand, Exception, ICommand>? exceptionHandler = null)
    {
        _thread = thread ?? throw new ArgumentNullException(nameof(thread));
        _exceptionHandler = exceptionHandler;
    }

    public void Execute()
    {
        // Подменяем цикл потока на опустошение очереди
        _thread.SetStrategy(() =>
        {
            if (!_thread.Queue.TryTake(out var cmd))
            {
                _thread.StopImmediately();
                return;
            }
            ExecuteDrained(cmd);
        });
    }

    private void ExecuteDrained(ICommand cmd)
    {
        try
        {
            cmd.Execute();
        }
        catch (Exception ex) when (_exceptionHandler is not null)
        {
            _exceptionHandler(cmd, ex).Execute();
        }
    }
}

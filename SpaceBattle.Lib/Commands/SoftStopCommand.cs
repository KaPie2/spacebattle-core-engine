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
            var drained = _thread.Queue.TryTake(out var cmd);
            IReadOnlyDictionary<bool, Action> step = new Dictionary<bool, Action>
            {
                [true] = () => ExecuteDrained(cmd!),
                [false] = () => _thread.StopImmediately()
            };
            step[drained]();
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

namespace SpaceBattle.Lib.Server;

internal interface IProgramReceiver
{
    IReservedCommands Begin(ICommand first, int count);
}

internal interface IReservedCommands : ICommandReceiver, IDisposable;

/// <summary>Owns only the steps not yet handed to the game queue.</summary>
public sealed class AdmittedProgram : IDisposable
{
    internal sealed record Step(CommandRequestDto Request, ICommand Command, ICommandResultReservation? Result);
    private readonly IReadOnlyList<Step> _steps;
    private readonly IReservedCommands _slots;
    private readonly object _gate = new();
    private int _next = 1;

    internal AdmittedProgram(IReadOnlyList<Step> steps, IReservedCommands slots)
    {
        _steps = steps;
        _slots = slots;
    }

    public bool SubmitNext()
    {
        lock (_gate)
        {
            return _next < _steps.Count && TrySubmitCurrentLocked();
        }
    }

    private bool TrySubmitCurrentLocked()
    {
        try { _slots.Receive(_steps[_next].Command); }
        catch (InvalidOperationException failure)
        {
            Cancel(failure.Message);
            return false;
        }
        _next++;
        return true;
    }

    public void Dispose()
    {
        lock (_gate) Cancel("Program stopped.");
    }

    private void Cancel(string reason)
    {
        while (_next < _steps.Count)
        {
            var step = _steps[_next++];
            var request = step.Request;
            step.Result?.Publish(new(request.GameId, request.Generation, request.CommandId!,
                "failed", new("program_cancelled", reason)));
        }
        _slots.Dispose();
    }
}

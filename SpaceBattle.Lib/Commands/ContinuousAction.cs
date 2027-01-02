using System.Collections.Concurrent;
using App;

namespace SpaceBattle.Lib;

// Each action has a single queued step. A stop changes what that step executes.
internal sealed class ContinuousAction(
    string? id, ConcurrentDictionary<string, ICommandInjectable> active) : ICommandInjectable
{
    private readonly CommandInjectableCommand _step = new();
    private readonly CommandInjectableCommand _repeat = new();
    private readonly object _gate = new();
    private ICommandReceiver? _firstReceiver;

    public ICommand Prepare(ICommand operation, ICommandReceiver receiver)
    {
        _firstReceiver = receiver;
        var step = new Step(this);
        _repeat.Inject(Ioc.Resolve<ICommand>("Commands.Send", step, receiver));
        _step.Inject(new MacroCommand([operation, _repeat]));
        return Ioc.Resolve<ICommand>("Commands.Send", step, new StartReceiver(this));
    }

    // Reserve the name on execution, never while resolving an unsubmitted order.
    private sealed class StartReceiver(ContinuousAction action) : ICommandReceiver
    {
        public void Receive(ICommand command) => action.Start(command);
    }

    private void Start(ICommand command)
    {
        ICommandReceiver? receiver;
        lock (_gate)
        {
            receiver = _firstReceiver;
            Guard.When(receiver is not null, () =>
            {
                Guard.Reject(id is not null && !active.TryAdd(id!, this),
                    () => new InvalidOperationException($"Action '{id}' is already running."));
                _firstReceiver = null;
            });
        }

        Guard.When(receiver is not null, () => DispatchFirst(receiver!, command));
    }

    private void DispatchFirst(ICommandReceiver receiver, ICommand command)
    {
        try { receiver.Receive(command); }
        catch
        {
            Inject(new EmptyCommand());
            throw;
        }
    }

    private sealed class Step(ContinuousAction action) : ICommand
    {
        public void Execute()
        {
            try { action._step.Execute(); }
            catch
            {
                action.Inject(new EmptyCommand());
                throw;
            }
        }
    }

    public void Inject(ICommand command)
    {
        lock (_gate)
        {
            ArgumentNullException.ThrowIfNull(command);
            _repeat.Inject(new EmptyCommand());
            _step.Inject(command);
            _firstReceiver = null;
            // A delayed stop for a previous run must not remove its replacement.
            Guard.When(id is not null, () => active.TryRemove(new KeyValuePair<string, ICommandInjectable>(id!, this)));
        }
    }
}

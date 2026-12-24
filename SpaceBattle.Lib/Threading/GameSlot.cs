namespace SpaceBattle.Lib;

public enum GameSlotState { Empty, Ready, Running }

/// <summary>Dispatcher-owned lease and mailbox. Never touches the game queue while leased.</summary>
public sealed class GameSlot(IScheduledGame game)
{
    private readonly Queue<ICommand> _arrivals = new();
    public IScheduledGame Game { get; } = game ?? throw new ArgumentNullException(nameof(game));
    public GameSlotState State { get; internal set; } = GameSlotState.Empty;

    public void Receive(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (State == GameSlotState.Running) _arrivals.Enqueue(command);
        else ((ICommandReceiver)Game).Receive(command);
    }

    internal void ReturnLease()
    {
        while (_arrivals.TryDequeue(out var command)) ((ICommandReceiver)Game).Receive(command);
        State = GameSlotState.Empty;
    }
}

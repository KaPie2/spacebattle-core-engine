namespace SpaceBattle.Lib;

public enum GameSlotState { Empty, Ready, Running }

/// <summary>Dispatcher-owned lease and mailbox. Never touches the game queue while leased.</summary>
public sealed class GameSlot(IScheduledGame game)
{
    private static readonly IReadOnlyDictionary<GameSlotState, Action<GameSlot, ICommand>> ReceiveByState =
        new Dictionary<GameSlotState, Action<GameSlot, ICommand>>
        {
            [GameSlotState.Empty] = (slot, cmd) => ((ICommandReceiver)slot.Game).Receive(cmd),
            [GameSlotState.Ready] = (slot, cmd) => ((ICommandReceiver)slot.Game).Receive(cmd),
            [GameSlotState.Running] = (slot, cmd) => slot._arrivals.Enqueue(cmd)
        };

    private readonly Queue<ICommand> _arrivals = new();
    public IScheduledGame Game { get; } = game ?? throw new ArgumentNullException(nameof(game));
    public GameSlotState State { get; internal set; } = GameSlotState.Empty;

    public void Receive(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        ReceiveByState[State](this, command);
    }

    internal void ReturnLease()
    {
        while (_arrivals.TryDequeue(out var command)) ((ICommandReceiver)Game).Receive(command);
        State = GameSlotState.Empty;
    }
}

namespace SpaceBattle.Lib;

/// <summary>Dispatcher-owned round-robin queue with exclusive game leases.</summary>
public sealed class GameScheduler
{
    private readonly Queue<GameSlot> _readyGames = new();
    private readonly Dictionary<IScheduledGame, GameSlot> _slots = new(ReferenceEqualityComparer.Instance);

    public GameSlot GetSlot(IScheduledGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (!_slots.TryGetValue(game, out var slot)) _slots.Add(game, slot = new GameSlot(game));
        return slot;
    }

    public void NotifyReady(IScheduledGame game)
    {
        var slot = GetSlot(game);
        if (slot.State == GameSlotState.Empty && game.HasWork)
        {
            slot.State = GameSlotState.Ready;
            _readyGames.Enqueue(slot);
        }
    }

    public bool TryLease(out GameSlot slot)
    {
        while (_readyGames.TryDequeue(out slot!))
        {
            if (!slot.Game.HasWork) { slot.State = GameSlotState.Empty; continue; }
            slot.State = GameSlotState.Running;
            return true;
        }
        slot = null!;
        return false;
    }

    public void Complete(GameSlot slot, bool reschedule = true)
    {
        if (slot.State != GameSlotState.Running) throw new InvalidOperationException("Game has no outstanding lease.");
        slot.ReturnLease();
        if (reschedule) NotifyReady(slot.Game);
    }

    // Synchronous composition retained for standalone callers, not the server runtime.
    public bool TryRunNext()
    {
        if (!TryLease(out var slot)) return false;
        try { slot.Game.Execute(); }
        catch { Complete(slot, false); throw; }
        Complete(slot);
        return true;
    }
}

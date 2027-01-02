namespace SpaceBattle.Lib;

/// <summary>Dispatcher-owned round-robin queue with exclusive game leases.</summary>
public sealed class GameScheduler
{
    private readonly LinkedList<GameSlot> _readyGames = new();
    private readonly Dictionary<GameSlot, Action> _onReturn = new();
    private readonly Dictionary<IScheduledGame, GameSlot> _slots = new(ReferenceEqualityComparer.Instance);

    public GameSlot GetSlot(IScheduledGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return _slots.TryGetValue(game, out var slot)
            ? slot
            : (_slots[game] = new GameSlot(game));
    }

    public void NotifyReady(IScheduledGame game)
    {
        var slot = GetSlot(game);
        if (slot.State == GameSlotState.Empty && game.HasWork)
        {
            slot.State = GameSlotState.Ready;
            _readyGames.AddLast(slot);
        }
    }

    public bool TryLease(out GameSlot slot) => TryLease(out slot, null);

    internal bool TryLease(out GameSlot slot, Func<IScheduledGame, bool>? releasing)
    {
        while (_readyGames.First is { } first)
        {
            var candidate = first.Value;
            _readyGames.RemoveFirst();
            if (releasing?.Invoke(candidate.Game) == true) continue;
            if (!candidate.Game.HasWork)
            {
                candidate.State = GameSlotState.Empty;
                continue;
            }
            candidate.State = GameSlotState.Running;
            slot = candidate;
            return true;
        }
        slot = null!;
        return false;
    }

    public void Complete(GameSlot slot, bool reschedule = true)
    {
        if (slot.State != GameSlotState.Running)
            throw new InvalidOperationException("Game has no outstanding lease.");
        slot.ReturnLease();
        var releasePending = _onReturn.Remove(slot, out var release);
        if (!reschedule) return;
        if (releasePending)
        {
            release!();
            return;
        }
        NotifyReady(slot.Game);
    }

    // Called at the transfer marker, on the source dispatcher. Never wait for an executor here.
    internal void Release(ScheduledGame game, Action detached)
    {
        var slot = GetSlot(game);
        void Detach()
        {
            _slots.Remove(game);
            detached();
        }

        if (slot.State == GameSlotState.Running)
        {
            _onReturn.Add(slot, Detach);
            return;
        }
        _readyGames.Remove(slot);
        Detach();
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

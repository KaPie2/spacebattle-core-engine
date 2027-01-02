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
        Guard.When(slot.State == GameSlotState.Empty && game.HasWork, () =>
        {
            slot.State = GameSlotState.Ready;
            _readyGames.AddLast(slot);
        });
    }

    public bool TryLease(out GameSlot slot) => TryLease(out slot, null);

    internal bool TryLease(out GameSlot slot, Func<IScheduledGame, bool>? releasing)
    {
        while (_readyGames.First is { } first)
        {
            var candidate = first.Value;
            _readyGames.RemoveFirst();
            var skipForRelease = releasing?.Invoke(candidate.Game) == true;
            Guard.When(!skipForRelease && !candidate.Game.HasWork, () => candidate.State = GameSlotState.Empty);
            bool canLease = !skipForRelease && candidate.Game.HasWork;
            while (canLease)
            {
                candidate.State = GameSlotState.Running;
                slot = candidate;
                return true;
            }
        }
        slot = null!;
        return false;
    }

    public void Complete(GameSlot slot, bool reschedule = true)
    {
        Guard.Require(slot.State == GameSlotState.Running, () => new InvalidOperationException("Game has no outstanding lease."));
        slot.ReturnLease();
        var releasePending = _onReturn.Remove(slot, out var release);
        IReadOnlyDictionary<bool, Action> completionHandlers = new Dictionary<bool, Action>
        {
            [true] = () => Guard.When(reschedule, release!),
            [false] = () => Guard.When(reschedule, () => NotifyReady(slot.Game))
        };
        completionHandlers[releasePending]();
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

        IReadOnlyDictionary<bool, Action> releaseHandlers = new Dictionary<bool, Action>
        {
            [true] = () => _onReturn.Add(slot, Detach),
            [false] = () =>
            {
                _readyGames.Remove(slot);
                Detach();
            }
        };
        releaseHandlers[slot.State == GameSlotState.Running]();
    }

    // Synchronous composition retained for standalone callers, not the server runtime.
    public bool TryRunNext()
    {
        var leased = TryLease(out var slot);
        Guard.When(leased, () => RunLeasedSync(slot));
        return leased;
    }

    private void RunLeasedSync(GameSlot slot)
    {
        try { slot.Game.Execute(); }
        catch { Complete(slot, false); throw; }
        Complete(slot);
    }
}

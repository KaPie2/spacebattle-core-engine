namespace SpaceBattle.Lib.Server;

public sealed partial class GameServerRuntime
{
    private readonly Dictionary<string, GameSession> _sessions;
    private readonly Func<GameSession, ScheduledGame> _schedule;
    private readonly Func<ICommand, Exception, ICommand> _handler;
    private readonly Dictionary<string, string> _exports = new(StringComparer.Ordinal);

    public async Task PauseForExportAsync(string id, string operation, CancellationToken token)
    {
        lock (_lifecycle)
        {
            Guard.Require(_routes.ContainsKey(id), () => new KeyNotFoundException(id));
            Guard.Reject(
                !CanAccept || _changes.ContainsKey(id) || _transfers.ContainsKey(id) || !_exports.TryAdd(id, operation),
                () => new InvalidOperationException("Game cannot be paused."));
        }
        try
        {
            bool drained = false;
            while (!drained)
            {
                token.ThrowIfCancellationRequested();
                lock (_lifecycle)
                {
                    Guard.Require(CanAccept, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
                    var route = _routes[id];
                    drained = route.Pending == 0 && !route.Owner.IsFaulted && !route.Owner.Dispatcher.HasLease(id);
                }
                await Task.Delay(5, token).ConfigureAwait(false);
            }
        }
        catch
        {
            FinishExport(id, operation, false);
            throw;
        }
    }

    public void FinishExport(string id, string operation, bool transferred)
    {
        lock (_lifecycle)
        {
            Guard.Require(_exports.TryGetValue(id, out var active) && active == operation,
                () => new InvalidOperationException("Stale export."));
            Guard.When(transferred, () => RetireExportedRouteLocked(id));
            _exports.Remove(id);
        }
    }

    private void RetireExportedRouteLocked(string id)
    {
        var route = _routes[id];
        Guard.Reject(route.Pending != 0 || route.Owner.Dispatcher.HasLease(id),
            () => new InvalidOperationException("Game is still running."));
        route.Owner.Dispatcher.Retire(id);
        _router.RemoveRoute(id);
        _routes.Remove(id);
        _receivers.Remove(id);
        _sessions.Remove(id);
    }

    public void ImportGame(GameSession session)
    {
        lock (_lifecycle)
        {
            Guard.Reject(
                !CanAccept || _routes.ContainsKey(session.Id) || session.RestoredGame is not null,
                () => new InvalidOperationException("Cannot install game."));
            var host = _workers.Where(w => w.Phase == LifecyclePhase.Running)
                .OrderBy(w => w.Pending).ThenBy(w => w.AssignedGames.Count).FirstOrDefault()
                ?? throw new InvalidOperationException("No available worker.");
            host.Dispatcher.RegisterEmpty(session.Id, _schedule(session));
            var proxy = new GameProxy(this, session, host, _handler);
            _sessions.Add(session.Id, session);
            _routes.Add(session.Id, proxy);
            _router.SetRoute(session.Id, proxy);
            _receivers.Add(session.Id, new RoutedReceiver(this, session.Id));
        }
    }
}

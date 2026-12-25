using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

/// <summary>Routes incoming commands to the worker inbox registered for each game.</summary>
public sealed class GameCommandRouter
{
    private readonly ConcurrentDictionary<string, IWorkerInbox> _routes = new(StringComparer.Ordinal);

    /// <summary>Sets the worker inbox used by subsequent lookups for the game.</summary>
    public void SetRoute(string gameId, IWorkerInbox inbox)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(inbox);

        _routes[gameId] = inbox;
    }

    internal void RemoveRoute(string id) => _routes.TryRemove(id, out _);

    // A transfer can replace a direct route with a stable proxy. Never overwrite it on recovery.
    internal void RegisterIfAbsent(string gameId, IWorkerInbox worker) => _routes.TryAdd(gameId, worker);

    internal void ReplaceIfOwned(string gameId, IWorkerInbox previous, IWorkerInbox replacement) =>
        _routes.TryUpdate(gameId, replacement, previous);

    public CommandRoutingResult Route(string gameId, ICommand command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(command);

        if (!_routes.TryGetValue(gameId, out var inbox))
        {
            return CommandRoutingResult.GameNotFound;
        }

        return inbox.TryEnqueue(new GameCommandMessage(gameId, command))
            ? CommandRoutingResult.Accepted
            : CommandRoutingResult.QueueFull;
    }
}

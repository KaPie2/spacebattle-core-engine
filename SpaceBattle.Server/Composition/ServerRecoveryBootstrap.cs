using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

/// <summary>Restores before admission and saves only after all worker threads have stopped.</summary>
public sealed class ServerRecoveryBootstrap(GameServerOptions options, ConfiguredGameFactory games,
    IGameScopeFactory scopes, Func<ICommand, Exception, ICommand> handler)
{
    private IReadOnlyDictionary<string, string>? _routes;
    private long _generation;

    public GameSession[] CreateSessions()
    {
        if (string.IsNullOrWhiteSpace(options.RestoreSnapshotPath))
        {
            options.Validate();
            return options.Games.Select(games.Create).ToArray();
        }
        var snapshot = new JsonServerSnapshotSerializer().Deserialize(File.ReadAllText(options.RestoreSnapshotPath));
        var validator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(snapshot, validator);
        if (!validator.IsValid) throw new InvalidOperationException(string.Join(" ", validator.Errors));
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Games = snapshot.Games.Select(game => new GameOptions
        {
            Id = game.GameId,
            Generation = game.Generation,
            Objects = game.State.Deserialize<GameStateSnapshotDto>(jsonOptions)!.Objects.Select(obj =>
                new MovingObjectOptions { Id = obj.Id, Position = obj.Position, Velocity = obj.Velocity }).ToList()
        }).ToList();
        options.Validate();
        var requestValidator = new ConfiguredRequestValidator(options.Games);
        foreach (var game in snapshot.Games)
        {
            foreach (var pending in game.State.Deserialize<GameStateSnapshotDto>(jsonOptions)!.PendingCommands ?? [])
            {
                var reason = requestValidator.Validate(pending);
                if (reason is not null || pending.ResultChannelId is not null)
                    throw new InvalidOperationException(reason ?? "Snapshot cannot restore a live result channel.");
            }
        }
        var validWorkers = Enumerable.Range(1, options.WorkerCount).Select(index => $"worker-{index}").ToHashSet();
        if (snapshot.Routes.Values.Any(id => !validWorkers.Contains(id)))
            throw new InvalidOperationException("Snapshot route does not match configured workers.");
        var pendingByWorker = snapshot.Games.GroupBy(game => snapshot.Routes[game.GameId]);
        if (pendingByWorker.Any(group => group.Sum(game =>
            game.State.Deserialize<GameStateSnapshotDto>(jsonOptions)!.PendingCommands?.Count ?? 0) > options.QueueCapacity))
            throw new InvalidOperationException("Snapshot backlog exceeds worker capacity.");
        var restore = new RestoredServerBuilder(scopes, games.CreateCommandFactory(),
            TimeSpan.FromMilliseconds(options.QuantumMilliseconds), handler,
            configureGame: (id, scope, objects) => games.Attach(id, scope, objects, registerObjectLookup: false));
        ServerSnapshotReader.Read(snapshot, restore);
        var state = restore.Build();
        _routes = state.Routes;
        _generation = state.Generation;
        return state.Games.Values.Select(game =>
            new GameSession(game.GameId, game.Scope, game.ScheduledGame, game.WorkerId)).ToArray();
    }

    public async Task SaveAfterStopAsync(GameServerRuntime runtime)
    {
        await runtime.StopAsync();
        if (string.IsNullOrWhiteSpace(options.SaveSnapshotPath)) return;
        var snapshot = games.CaptureStopped(options.Games, options.WorkerCount, runtime.GameRoutes(), _generation);
        var path = Path.GetFullPath(options.SaveSnapshotPath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, new JsonServerSnapshotSerializer().Serialize(snapshot));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

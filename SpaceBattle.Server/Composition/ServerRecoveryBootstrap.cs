using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

/// <summary>Restores before admission and saves only after all worker threads have stopped.</summary>
public sealed class ServerRecoveryBootstrap(GameServerOptions options, ConfiguredGameFactory games,
    IGameScopeFactory scopes, Func<ICommand, Exception, ICommand> handler)
{
    private long _generation;
    private readonly Dictionary<string, GameModeSnapshotDto> _restoredModes = new(StringComparer.Ordinal);

    public GameSession[] CreateSessions() =>
        string.IsNullOrWhiteSpace(options.RestoreSnapshotPath)
            ? CreateConfiguredSessions()
            : RestoreConfiguredSessions(options.RestoreSnapshotPath!);

    private GameSession[] CreateConfiguredSessions()
    {
        options.Validate();
        return options.Games.Select(item => games.Create(item) with { Publish = games.Publish }).ToArray();
    }

    private GameSession[] RestoreConfiguredSessions(string snapshotPath)
    {
        var snapshot = new JsonServerSnapshotSerializer().Deserialize(File.ReadAllText(snapshotPath));
        var validator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(snapshot, validator);
        Guard.Require(validator.IsValid, () => new InvalidOperationException(string.Join(" ", validator.Errors)));
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var states = snapshot.Games.ToDictionary(game => game.GameId,
            game => game.State.Deserialize<GameStateSnapshotDto>(jsonOptions)!);
        Guard.Reject(states.Values.Any(state => state.Objects is null),
            () => new InvalidOperationException("Snapshot requires an objects array for each game."));
        options.Games = snapshot.Games.Select(game => FromState(game.GameId, game.Generation, states[game.GameId])).ToList();
        options.Validate();
        var requestValidator = new ConfiguredRequestValidator(options.Games);
        foreach (var pending in snapshot.Games.SelectMany(game => states[game.GameId].PendingCommands ?? []))
        {
            var reason = requestValidator.Validate(pending);
            Guard.Require(reason is null && pending.ResultChannelId is null,
                () => new InvalidOperationException(reason ?? "Snapshot cannot restore a live result channel."));
        }
        var validWorkers = Enumerable.Range(1, options.WorkerCount).Select(index => $"worker-{index}").ToHashSet();
        Guard.Reject(snapshot.Routes.Count != snapshot.Games.Count || snapshot.Routes.Values.Any(id => !validWorkers.Contains(id)),
            () => new InvalidOperationException("Snapshot route does not match configured workers."));
        var pendingByWorker = snapshot.Games.GroupBy(game => snapshot.Routes[game.GameId]);
        Guard.Reject(pendingByWorker.Any(group => group.Sum(game =>
            states[game.GameId].PendingCommands?.Count ?? 0) > options.QueueCapacity),
            () => new InvalidOperationException("Snapshot backlog exceeds worker capacity."));
        var restore = new RestoredServerBuilder(scopes, games.CreateCommandFactory(),
            TimeSpan.FromMilliseconds(options.QuantumMilliseconds), handler,
            configureGamePolicy: (id, scope, objects, rules, commands) =>
                games.Attach(id, scope, objects, registerObjectLookup: false, rules: rules, commands: commands));
        ServerSnapshotReader.Read(snapshot, restore);
        var state = restore.Build();
        _generation = state.Generation;
        foreach (var game in state.Games.Values.Where(game => game.Session is not null))
        {
            games.RestoreSession(game.GameId, game.Session!);
            _restoredModes.Add(game.GameId, game.Session!.Mode);
        }
        return state.Games.Values.Select(game =>
            new GameSession(game.GameId, game.Scope, game.ScheduledGame, game.WorkerId, games.Publish)).ToArray();
    }

    internal static GameOptions FromState(string id, long generation, GameStateSnapshotDto state) => new GameOptions
    {
        Id = id,
        Generation = generation,
        Objects = state.Objects.Select(obj =>
            new MovingObjectOptions
            {
                Id = obj.Id,
                Position = obj.Position,
                Velocity = obj.Velocity,
                Speed = obj.Speed,
                Direction = [obj.Direction, obj.AngleDenominator],
                AngleVelocity = [obj.AngularVelocity, obj.AngleDenominator],
                FuelLevel = obj.FuelLevel,
                FuelConsumption = obj.FuelConsumption,
                Health = obj.Health,
                MaxHealth = obj.MaxHealth
            }).ToList()
    };

    public void RestoreModes(GameModeRegistry modes, IHostApplicationLifetime lifetime)
    {
        foreach (var (id, mode) in _restoredModes)
            modes.Restore(id, mode, lifetime);
        _restoredModes.Clear();
    }

    public async Task SaveAfterStopAsync(GameServerRuntime runtime, GameModeRegistry? modes = null)
    {
        await runtime.StopAsync();
        await Guard.Match(
            string.IsNullOrWhiteSpace(options.SaveSnapshotPath),
            () => Task.CompletedTask,
            () => WriteValidatedSnapshotAsync(runtime, modes));
    }

    private async Task WriteValidatedSnapshotAsync(GameServerRuntime runtime, GameModeRegistry? modes)
    {
        var routes = runtime.StoppedRoutes();
        var snapshot = games.CaptureStopped(options.Games, routes, _generation, modes);
        var validator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(snapshot, validator);
        Guard.Require(validator.IsValid, () => new InvalidOperationException(string.Join(" ", validator.Errors)));
        var path = Path.GetFullPath(options.SaveSnapshotPath!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, new JsonServerSnapshotSerializer().Serialize(snapshot));
            File.Move(temporary, path, overwrite: true);
        }
        finally { Guard.When(File.Exists(temporary), () => File.Delete(temporary)); }
    }
}

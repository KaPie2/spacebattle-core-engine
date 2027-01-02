using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class StateEndpoints
{
    public static void MapState(this WebApplication app, GameServerRuntime runtime,
        GameServerOptions options, ConfiguredGameFactory factory, GameModeRegistry? modes = null,
        ServerMigrationService? migration = null, RouteGroupBuilder? play = null)
    {
        var serverId = options.ServerId;
        app.MapGet("/workers", () =>
        {
            var workers = runtime.Observe();
            return Results.Ok(new
            {
                serverId,
                pending = workers.Sum(w => (long)w.Pending),
                capacity = workers.Sum(w => (long)w.Capacity),
                busyExecutors = workers.Sum(w => w.BusyExecutors),
                availableExecutors = workers.Sum(w => w.AvailableExecutors),
                workers
            });
        });

        IEnumerable<GameView> Games() => runtime.Observe().SelectMany(w => w.Games);
        app.MapGet("/games", (bool? includeProxies) =>
        {
            lock (options.GameGate)
            {
                var generations = options.Games.ToDictionary(game => game.Id, game => game.Generation);
                var list = Games().Select(game => (object)new
                {
                    serverId,
                    game.GameId,
                    game.WorkerId,
                    game.Running,
                    game.Accepting,
                    game.Pending,
                    generation = generations[game.GameId]
                }).ToList();
                Guard.When(includeProxies == true && migration is not null, () =>
                    list.AddRange(migration!.ProxyIds().Select(gameId => (object)new { gameId, proxied = true })));
                return Results.Ok(list);
            }
        });
        IResult LocalState(string id)
        {
            lock (options.GameGate)
            {
                var game = Games().SingleOrDefault(g => g.GameId == id);
                return game is null
                    ? Results.NotFound()
                    : Results.Ok(new
                    {
                        serverId,
                        game.GameId,
                        game.WorkerId,
                        game.Running,
                        game.Accepting,
                        game.Pending,
                        generation = options.Games.Single(item => item.Id == id).Generation,
                        ships = factory.ReadShips(id),
                        exportTarget = migration?.ExportTarget(id),
                        rules = factory.ReadRules(id),
                        rulesDsl = GameRulesDsl.Format(factory.ReadRules(id)),
                        defaultRules = factory.ReadDefaultRules(),
                        defaultRulesDsl = GameRulesDsl.Format(factory.ReadDefaultRules()),
                        commands = factory.ReadAllowedCommands(id),
                        allCommands = factory.ReadDefinedCommands(id),
                        mode = modes?.ReadMode(id) ?? new GameModeViewDto("realtime", "manual", false),
                        collision = factory.ReadCollision(id),
                        lastShot = factory.ReadLastShot(id),
                        outcome = factory.ReadOutcome(id)
                    });
            }
        }

        play?.MapGet("/{id}/state", LocalState);
        app.MapGet("/games/{id}/state", (string id, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("state", null, token) ?? Task.FromResult(LocalState(id)));
    }
}

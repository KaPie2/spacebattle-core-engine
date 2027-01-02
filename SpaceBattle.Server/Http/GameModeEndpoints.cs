using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class GameModeEndpoints
{
    public static void MapModes(this WebApplication app, GameServerRuntime runtime, GameModeRegistry modes,
        ServerMigrationService? migration = null, RouteGroupBuilder? play = null)
    {
        // Also cancel delayed steps on hosts without inter-server migration.
        app.Lifetime.ApplicationStopping.Register(modes.StopAll);

        IResult WithLocalGame(string id, Func<IResult> action)
        {
            lock (modes.GameGate)
            {
                return !runtime.TryGet(id, out _)
                    ? Results.NotFound(new GameProgramResponseDto(false, SubmissionReasons.UnknownGame))
                    : migration?.ExportTarget(id) is not null
                        ? Results.Conflict(new GameProgramResponseDto(false, SubmissionReasons.Migrating))
                        : action();
            }
        }

        async Task<IResult> Change<T>(string id, Func<Func<T>> prepare)
        {
            try
            {
                return await ExecuteLockedChangeAsync(id, prepare);
            }
            catch (ArgumentException error)
            {
                return Results.BadRequest(new { reason = error.Message });
            }
            catch (InvalidOperationException error)
            {
                return ProgramResponse(new(false, error.Message));
            }
        }

        async Task<IResult> ExecuteLockedChangeAsync<T>(string id, Func<Func<T>> prepare)
        {
            Task<T>? pending = null;
            IResult? blocked = null;
            lock (modes.GameGate)
            {
                blocked = migration?.ExportTarget(id) is not null
                    ? Results.Conflict(new GameProgramResponseDto(false, SubmissionReasons.Migrating))
                    : !runtime.TryGet(id, out _)
                        ? Results.NotFound(new GameProgramResponseDto(false, SubmissionReasons.UnknownGame))
                        : null;
                pending = blocked is null ? ScheduleChange(id, prepare()) : null;
            }
            // Never wait for the owner while holding the migration lock.
            return blocked ?? Results.Ok(await pending!);
        }

        Task<T> ScheduleChange<T>(string id, Func<T> apply) =>
            runtime.ChangeAsync(id, () =>
            {
                lock (modes.GameGate) return apply();
            });

        Task<IResult> Mode(string id, SetGameModeRequestDto request) =>
            Change(id, () => modes.PrepareMode(id, request));
        play?.MapPost("/{id}/mode", Mode);
        app.MapPost("/games/{id}/mode", (string id, SetGameModeRequestDto request, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("mode", request, token) ??
            Mode(id, request));

        IResult ValidateRules(string id, ValidateRulesDslRequestDto request) => WithLocalGame(id, () =>
        {
            var result = modes.ValidateRulesDsl(id, request.Dsl);
            return Results.Ok(result);
        });
        play?.MapPost("/{id}/rules/validate", ValidateRules);
        app.MapPost("/games/{id}/rules/validate", (string id, ValidateRulesDslRequestDto request, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("rules/validate", request, token) ??
            Task.FromResult(ValidateRules(id, request)));

        Task<IResult> Start(string id, StartGameRequestDto request) =>
            Change(id, () => modes.PrepareStart(id, request));
        play?.MapPost("/{id}/start", Start);
        app.MapPost("/games/{id}/start", (string id, StartGameRequestDto request, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("start", request, token) ??
            Start(id, request));

        Task<IResult> Exit(string id) => Change<GameOutcomeDto>(id, () => () => modes.ExitGame(id));
        play?.MapPost("/{id}/exit", Exit);
        app.MapPost("/games/{id}/exit", (string id, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("exit", new { }, token) ??
            Exit(id));

        app.MapPost("/games/{id}/program", async Task<IResult> (string id, GameProgramRequestDto request) =>
        {
            return migration?.Proxy(id) is { } proxy
                ? ProgramResponse(await proxy.StartProgramAsync(request))
                : WithLocalGame(id, () => ProgramResponse(modes.StartProgram(id, request)));
        }).WithMetadata(new PlayerAction());
    }

    internal static IResult ProgramResponse(GameProgramResponseDto result)
    {
        return result.Accepted
            ? Results.Accepted(value: result)
            : Results.Json(result, statusCode: result.Reason switch
            {
                SubmissionReasons.UnknownGame => 404,
                SubmissionReasons.ChangingGame or SubmissionReasons.StaleGeneration or SubmissionReasons.Migrating or SubmissionReasons.ResultChannelUnavailable => 409,
                SubmissionReasons.QueueFull or SubmissionReasons.ResultChannelFull => 429,
                SubmissionReasons.DeliveryUncertain => 502,
                SubmissionReasons.ServerStopped => 503,
                _ => 400
            });
    }
}

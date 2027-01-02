using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class GameModeEndpoints
{
    public static void MapModes(this WebApplication app, GameServerRuntime runtime, GameModeRegistry modes,
        ServerMigrationService? migration = null, RouteGroupBuilder? play = null)
    {
        IResult WithLocalGame(string id, Func<IResult> action)
        {
            lock (modes.GameGate)
            {
                if (!runtime.TryGet(id, out _))
                    return Results.NotFound(new GameProgramResponseDto(false, SubmissionReasons.UnknownGame));
                if (migration?.ExportTarget(id) is not null)
                    return Results.Conflict(new GameProgramResponseDto(false, SubmissionReasons.Migrating));
                return action();
            }
        }

        IResult Mode(string id, SetGameModeRequestDto request) => WithLocalGame(id, () =>
        {
            try
            {
                var view = modes.SetMode(id, request);
                return Results.Ok(view);
            }
            catch (ArgumentException error)
            {
                return Results.BadRequest(new { reason = error.Message });
            }
        });
        play?.MapPost("/{id}/mode", Mode);
        app.MapPost("/games/{id}/mode", (string id, SetGameModeRequestDto request, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("mode", request, token) ??
            Task.FromResult(Mode(id, request)));

        IResult ValidateRules(string id, ValidateRulesDslRequestDto request) => WithLocalGame(id, () =>
        {
            var result = modes.ValidateRulesDsl(id, request.Dsl);
            return Results.Ok(result);
        });
        play?.MapPost("/{id}/rules/validate", ValidateRules);
        app.MapPost("/games/{id}/rules/validate", (string id, ValidateRulesDslRequestDto request, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("rules/validate", request, token) ??
            Task.FromResult(ValidateRules(id, request)));

        IResult Start(string id, StartGameRequestDto request) => WithLocalGame(id, () =>
        {
            try
            {
                var view = modes.StartGame(id, request);
                return Results.Ok(view);
            }
            catch (ArgumentException error)
            {
                return Results.BadRequest(new { reason = error.Message });
            }
        });
        play?.MapPost("/{id}/start", Start);
        app.MapPost("/games/{id}/start", (string id, StartGameRequestDto request, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("start", request, token) ??
            Task.FromResult(Start(id, request)));

        IResult Exit(string id) => WithLocalGame(id, () =>
        {
            var outcome = modes.ExitGame(id);
            return Results.Ok(outcome);
        });
        play?.MapPost("/{id}/exit", Exit);
        app.MapPost("/games/{id}/exit", (string id, CancellationToken token) =>
            migration?.Proxy(id)?.RequestAsync("exit", new { }, token) ??
            Task.FromResult(Exit(id)));

        app.MapPost("/games/{id}/program", async Task<IResult> (string id, GameProgramRequestDto request) =>
        {
            if (migration?.Proxy(id) is { } proxy)
                return ProgramResponse(await proxy.StartProgramAsync(request));
            return WithLocalGame(id, () => ProgramResponse(modes.StartProgram(id, request)));
        }).WithMetadata(new PlayerAction());
    }

    internal static IResult ProgramResponse(GameProgramResponseDto result)
    {
        if (result.Accepted) return Results.Accepted(value: result);
        var status = result.Reason switch
        {
            SubmissionReasons.UnknownGame => 404,
            SubmissionReasons.StaleGeneration or SubmissionReasons.Migrating or SubmissionReasons.ResultChannelUnavailable => 409,
            SubmissionReasons.QueueFull or SubmissionReasons.ResultChannelFull => 429,
            SubmissionReasons.DeliveryUncertain => 502,
            SubmissionReasons.ServerStopped => 503,
            _ => 400
        };
        return Results.Json(result, statusCode: status);
    }
}

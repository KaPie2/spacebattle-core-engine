using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class GameModeEndpoints
{
    public static void MapModes(this WebApplication app, GameServerRuntime runtime, GameModeRegistry modes,
        ServerMigrationService? migration = null)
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

        app.MapPost("/games/{id}/mode", (string id, SetGameModeRequestDto request) => WithLocalGame(id, () =>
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
        }));

        app.MapPost("/games/{id}/start", (string id, StartGameRequestDto request) => WithLocalGame(id, () =>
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
        }));

        app.MapPost("/games/{id}/exit", (string id) => WithLocalGame(id, () =>
        {
            var outcome = modes.ExitGame(id);
            return Results.Ok(outcome);
        }));

        app.MapPost("/games/{id}/program", (string id, GameProgramRequestDto request) => WithLocalGame(id, () =>
        {
            var result = modes.StartProgram(id, request);
            if (!result.Accepted)
            {
                var code = result.Reason == SubmissionReasons.StaleGeneration ? 409 : 400;
                return Results.Json(result, statusCode: code);
            }

            return Results.Accepted(value: result);
        }));
    }
}

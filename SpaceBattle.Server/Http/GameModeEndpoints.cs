using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public static class GameModeEndpoints
{
    public static void MapModes(this WebApplication app, GameServerRuntime runtime, GameModeRegistry modes)
    {
        app.MapPost("/games/{id}/mode", (string id, SetGameModeRequestDto request) =>
        {
            if (!runtime.TryGet(id, out _))
                return Results.NotFound(new { reason = SubmissionReasons.UnknownGame });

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

        app.MapPost("/games/{id}/rules/validate", (string id, ValidateRulesDslRequestDto request) =>
        {
            if (!runtime.TryGet(id, out _))
                return Results.NotFound(new { reason = SubmissionReasons.UnknownGame });

            return Results.Ok(modes.ValidateRulesDsl(id, request.Dsl));
        });

        app.MapPost("/games/{id}/start", (string id, StartGameRequestDto request) =>
        {
            if (!runtime.TryGet(id, out _))
                return Results.NotFound(new { reason = SubmissionReasons.UnknownGame });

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

        app.MapPost("/games/{id}/exit", (string id) =>
        {
            if (!runtime.TryGet(id, out _))
                return Results.NotFound(new { reason = SubmissionReasons.UnknownGame });

            var outcome = modes.ExitGame(id);
            return Results.Ok(outcome);
        });

        app.MapPost("/games/{id}/program", (string id, GameProgramRequestDto request) =>
        {
            if (!runtime.TryGet(id, out _))
                return Results.NotFound(new GameProgramResponseDto(false, SubmissionReasons.UnknownGame));

            var result = modes.StartProgram(id, request);
            if (!result.Accepted)
            {
                var code = result.Reason == SubmissionReasons.StaleGeneration ? 409 : 400;
                return Results.Json(result, statusCode: code);
            }

            return Results.Accepted(value: result);
        });
    }
}

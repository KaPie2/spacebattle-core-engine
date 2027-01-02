using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class CommandEndpoint(CommandSubmissionService submissions, ServerMigrationService? migration = null)
{
    public async Task<IResult> Handle(CommandRequestDto request)
    {
        var response = migration is null ? submissions.Submit(request) : await migration.SubmitAsync(request);
        var status = response.Accepted ? StatusCodes.Status202Accepted : response.Reason switch
        {
            SubmissionReasons.Migrating or SubmissionReasons.ChangingGame => StatusCodes.Status409Conflict,
            SubmissionReasons.DeliveryUncertain => StatusCodes.Status502BadGateway,
            SubmissionReasons.UnknownGame => StatusCodes.Status404NotFound,
            SubmissionReasons.QueueFull => StatusCodes.Status429TooManyRequests,
            SubmissionReasons.ResultChannelFull => StatusCodes.Status429TooManyRequests,
            SubmissionReasons.ResultChannelUnavailable => StatusCodes.Status409Conflict,
            SubmissionReasons.ServerStopped => StatusCodes.Status503ServiceUnavailable,
            SubmissionReasons.StaleGeneration => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return Results.Json(response, statusCode: status);
    }
}

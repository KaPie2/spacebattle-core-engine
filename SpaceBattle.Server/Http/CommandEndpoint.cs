using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class CommandEndpoint(CommandSubmissionService submissions)
{
    public IResult Handle(CommandRequestDto request)
    {
        var response = submissions.Submit(request);
        var status = response.Accepted ? StatusCodes.Status202Accepted : response.Reason switch
        {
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

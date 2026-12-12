using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class CommandEndpoint(CommandSubmissionService submissions,
    Func<CommandRequestDto, Task<CommandAcceptedResponseDto>>? submitAsync = null)
{
    public async Task<IResult> Handle(CommandRequestDto request)
    {
        var response = submitAsync is null ? submissions.Submit(request) : await submitAsync(request);
        var status = response.Accepted ? StatusCodes.Status202Accepted : response.Reason switch
        {
            SubmissionReasons.UnknownGame => StatusCodes.Status404NotFound,
            SubmissionReasons.QueueFull => StatusCodes.Status429TooManyRequests,
            SubmissionReasons.ResultChannelFull => StatusCodes.Status429TooManyRequests,
            SubmissionReasons.ResultChannelUnavailable => StatusCodes.Status409Conflict,
            SubmissionReasons.ServerStopped => StatusCodes.Status503ServiceUnavailable,
            SubmissionReasons.StaleGeneration => StatusCodes.Status409Conflict,
            "Game is being transferred." => StatusCodes.Status409Conflict,
            "Remote delivery is uncertain." => StatusCodes.Status502BadGateway,
            "Result channel cannot follow a transferred game." => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return Results.Json(response, statusCode: status);
    }
}

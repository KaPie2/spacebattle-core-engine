using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class CommandEndpoint(CommandSubmissionService submissions, ServerMigrationService? migration = null)
{
    private static readonly IReadOnlyDictionary<string, int> StatusByReason =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [SubmissionReasons.UnknownGame] = StatusCodes.Status404NotFound,
            [SubmissionReasons.ChangingGame] = StatusCodes.Status409Conflict,
            [SubmissionReasons.StaleGeneration] = StatusCodes.Status409Conflict,
            [SubmissionReasons.Migrating] = StatusCodes.Status409Conflict,
            [SubmissionReasons.ResultChannelUnavailable] = StatusCodes.Status409Conflict,
            [SubmissionReasons.QueueFull] = StatusCodes.Status429TooManyRequests,
            [SubmissionReasons.ResultChannelFull] = StatusCodes.Status429TooManyRequests,
            [SubmissionReasons.DeliveryUncertain] = StatusCodes.Status502BadGateway,
            [SubmissionReasons.ServerStopped] = StatusCodes.Status503ServiceUnavailable
        };

    internal static int RejectionStatus(string? reason) =>
        reason is not null && StatusByReason.TryGetValue(reason, out var status)
            ? status
            : StatusCodes.Status400BadRequest;

    public async Task<IResult> Handle(CommandRequestDto request)
    {
        var response = migration is null ? submissions.Submit(request) : await migration.SubmitAsync(request);
        var status = response.Accepted ? StatusCodes.Status202Accepted : RejectionStatus(response.Reason);
        return Results.Json(response, statusCode: status);
    }
}

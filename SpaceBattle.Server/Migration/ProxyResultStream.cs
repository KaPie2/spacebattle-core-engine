using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

// Result channel identifiers never cross the process boundary.
internal sealed record ProxySubmission(string GameId, CommandRequestDto? Command, GameProgramRequestDto? Program,
    bool ReportResults);

internal sealed class ProxyResultStream(ProxySubmission request, ResultChannelRegistry? channels,
    Func<string?, GameProgramResponseDto> submit) : IResult
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly TimeSpan ResultTimeout = TimeSpan.FromSeconds(30);

    public async Task ExecuteAsync(HttpContext context)
    {
        var response = context.Response;
        response.ContentType = "application/x-ndjson";
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        lifetime.CancelAfter(ResultTimeout);
        async Task WriteAsync<T>(T value)
        {
            await response.WriteAsync(JsonSerializer.Serialize(value, Json) + "\n", lifetime.Token);
            await response.Body.FlushAsync(lifetime.Token);
        }

        ResultChannel? channel = null;
        try
        {
            Guard.Reject(string.IsNullOrWhiteSpace(request.GameId),
                () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
            channel = request.ReportResults
                ? (channels?.Open() ?? throw new InvalidOperationException(SubmissionReasons.ResultChannelUnavailable))
                : null;

            var admission = submit(channel?.Id);
            await WriteAsync(admission);
            await (admission.Accepted && channel is not null
                ? StreamResultsAsync(channel, admission.CommandIds!, WriteAsync, lifetime.Token)
                : Task.CompletedTask);
        }
        catch (System.Threading.Channels.ChannelClosedException) { }
        catch (InvalidOperationException error)
        {
            await WriteAsync(new GameProgramResponseDto(false, error.Message));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { Guard.When(channel is not null, () => channels!.Finish(channel!)); }
    }

    private static async Task StreamResultsAsync(
        ResultChannel channel,
        IReadOnlyList<string> commandIds,
        Func<CommandResultDto, Task> writeAsync,
        CancellationToken token)
    {
        foreach (var _ in commandIds)
        {
            var result = await channel.Messages.ReadAsync(token);
            await writeAsync(result);
            channel.ReleaseSent();
        }
    }
}

using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

/// <summary>One hop to the confirmed owner. Only the original server knows the browser channel.</summary>
internal sealed class RemoteGameProxy(string gameId, string peer, HttpMigrationTransport transport,
    ResultChannelRegistry? channels, SemaphoreSlim capacity, int timeout, CancellationToken stopping)
{
    public Task<IResult> RequestAsync(string action, object? body, CancellationToken aborted) =>
        !capacity.Wait(0)
            ? Task.FromResult(Results.StatusCode(429))
            : ExecuteProxyRequestAsync(action, body, aborted);

    private async Task<IResult> ExecuteProxyRequestAsync(string action, object? body, CancellationToken aborted)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping, aborted);
            deadline.CancelAfter(timeout);
            using var response = await transport.SendProxyAsync(peer,
                $"{Uri.EscapeDataString(gameId)}/{action}", body, deadline.Token);
            var json = await response.Content.ReadAsByteArrayAsync(deadline.Token);
            return Results.Content(System.Text.Encoding.UTF8.GetString(json), "application/json",
                statusCode: (int)response.StatusCode);
        }
        catch (Exception error) when (IsTransportError(error)) { return Results.StatusCode(502); }
        finally { capacity.Release(); }
    }

    public async Task<CommandAcceptedResponseDto> SubmitAsync(CommandRequestDto command)
    {
        var error = new CommandRequestValidator().Validate(command);
        return error is not null
            ? new(false, error, command.CommandId)
            : command.ResultChannelId is null
                ? await ForwardWithoutChannelAsync(command)
                : await ForwardWithChannelAsync(command);
    }

    private async Task<CommandAcceptedResponseDto> ForwardWithoutChannelAsync(CommandRequestDto command)
    {
        return !capacity.Wait(0)
            ? new(false, SubmissionReasons.QueueFull, command.CommandId)
            : await SendForwardedAsync(command);
    }

    private async Task<CommandAcceptedResponseDto> SendForwardedAsync(CommandRequestDto command)
    {
        try
        {
            return await transport.ForwardAsync(peer, new(gameId, command.Command, command.Arguments,
                command.Generation, command.CommandId), stopping);
        }
        finally { capacity.Release(); }
    }

    private async Task<CommandAcceptedResponseDto> ForwardWithChannelAsync(CommandRequestDto command)
    {
        var result = await SendAsync(new(gameId, command with { ResultChannelId = null }, null, true),
            command.ResultChannelId, 1, command.Generation);
        return new(result.Accepted, result.Reason, command.CommandId);
    }

    public Task<GameProgramResponseDto> StartProgramAsync(GameProgramRequestDto program) =>
        program.Steps is not { Count: > 0 and <= 50 }
            ? Task.FromResult(new GameProgramResponseDto(false, SubmissionReasons.InvalidArguments))
            : SendAsync(new(gameId, null, program with { ResultChannelId = null }, program.ResultChannelId is not null),
                program.ResultChannelId, program.Steps.Count, program.Generation);

    private Task<GameProgramResponseDto> SendAsync(ProxySubmission request, string? channelId, int count, long generation) =>
        !capacity.Wait(0)
            ? Task.FromResult(new GameProgramResponseDto(false, SubmissionReasons.QueueFull))
            : ExecuteStreamingAsync(request, channelId, count, generation);

    private async Task<GameProgramResponseDto> ExecuteStreamingAsync(
        ProxySubmission request,
        string? channelId,
        int count,
        long generation)
    {
        var slots = new List<ICommandResultReservation>();
        HttpResponseMessage? response = null;
        var streaming = false;
        try
        {
            Guard.Require(channelId is null || channels is not null,
                () => new InvalidOperationException(SubmissionReasons.ResultChannelUnavailable));
            Guard.When(channelId is not null, () =>
            {
                for (var i = 0; i < count; i++) slots.Add(channels!.Reserve(channelId!));
            });

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            deadline.CancelAfter(timeout);
            response = await transport.SendProxyAsync(peer, "execute", request, deadline.Token);
            response.EnsureSuccessStatusCode();
            var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
            var admission = await ReadAsync<GameProgramResponseDto>(reader, deadline.Token);
            return Guard.Match(
                !admission.Accepted || channelId is null,
                () => admission,
                () =>
                {
                    var ids = admission.CommandIds;
                    Guard.Require(ids is not null && ids.Count == count && !ids.Any(string.IsNullOrWhiteSpace)
                        && ids.Distinct().Count() == count && !(request.Command is { } command && ids[0] != command.CommandId),
                        () => new IOException("Unexpected command IDs in proxy response."));

                    // Keep the response and quota until execution, without delaying HTTP 202.
                    streaming = true;
                    _ = RelayAsync(response, reader, generation, ids!.Zip(slots).ToDictionary(p => p.First, p => p.Second));
                    return admission;
                });
        }
        catch (InvalidOperationException error)
        {
            return new(false, error.Message);
        }
        catch (Exception error) when (IsTransportError(error))
        {
            return new(false, SubmissionReasons.DeliveryUncertain);
        }
        finally
        {
            Guard.When(!streaming, () =>
            {
                response?.Dispose();
                foreach (var slot in slots) slot.Dispose();
                capacity.Release();
            });
        }
    }

    private async Task RelayAsync(HttpResponseMessage response, StreamReader reader, long generation,
        Dictionary<string, ICommandResultReservation> remaining)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        lifetime.CancelAfter(ProxyResultStream.ResultTimeout);
        try
        {
            while (remaining.Count > 0)
            {
                var result = await ReadAsync<CommandResultDto>(reader, lifetime.Token);
                ICommandResultReservation? slot = null;
                var validResult = result.GameId == gameId
                    && result.Generation == generation
                    && !string.IsNullOrEmpty(result.CommandId)
                    && remaining.Remove(result.CommandId, out slot);
                Guard.Require(validResult, () => new IOException("Unexpected proxy result."));
                slot!.Publish(result);
            }
        }
        catch (Exception error) when (IsTransportError(error))
        {
            foreach (var (id, slot) in remaining)
                slot.Publish(new(gameId, generation, id, "unknown", new("result_unavailable", "Результат не получен")));
        }
        finally
        {
            reader.Dispose();
            response.Dispose();
            capacity.Release();
        }
    }

    private static async Task<T> ReadAsync<T>(StreamReader reader, CancellationToken token) =>
        JsonSerializer.Deserialize<T>(await reader.ReadLineAsync(token) ?? throw new EndOfStreamException(),
            ProxyResultStream.Json) ?? throw new IOException("Empty proxy response.");

    private static bool IsTransportError(Exception error) =>
        error is IOException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException;
}

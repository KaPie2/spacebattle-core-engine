using System.Text.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

/// <summary>One hop to the confirmed owner. Only the original server knows the browser channel.</summary>
internal sealed class RemoteGameProxy(string gameId, string peer, HttpMigrationTransport transport,
    ResultChannelRegistry? channels, SemaphoreSlim capacity, int timeout, CancellationToken stopping)
{
    public async Task<IResult> RequestAsync(string action, object? body, CancellationToken aborted)
    {
        if (!capacity.Wait(0)) return Results.StatusCode(429);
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
        if (new CommandRequestValidator().Validate(command) is { } error)
            return new(false, error, command.CommandId);
        if (command.ResultChannelId is null)
        {
            if (!capacity.Wait(0)) return new(false, SubmissionReasons.QueueFull, command.CommandId);
            try
            {
                return await transport.ForwardAsync(peer, new(gameId, command.Command, command.Arguments,
                    command.Generation, command.CommandId), stopping);
            }
            finally { capacity.Release(); }
        }
        var result = await SendAsync(new(gameId, command with { ResultChannelId = null }, null, true),
            command.ResultChannelId, 1, command.Generation);
        return new(result.Accepted, result.Reason, command.CommandId);
    }

    public Task<GameProgramResponseDto> StartProgramAsync(GameProgramRequestDto program)
    {
        if (program.Steps is not { Count: > 0 and <= 50 })
            return Task.FromResult(new GameProgramResponseDto(false, SubmissionReasons.InvalidArguments));
        return SendAsync(new(gameId, null, program with { ResultChannelId = null }, program.ResultChannelId is not null),
            program.ResultChannelId, program.Steps.Count, program.Generation);
    }

    private async Task<GameProgramResponseDto> SendAsync(ProxySubmission request, string? channelId, int count, long generation)
    {
        if (!capacity.Wait(0)) return new(false, SubmissionReasons.QueueFull);
        var slots = new List<ICommandResultReservation>();
        HttpResponseMessage? response = null;
        var streaming = false;
        try
        {
            if (channelId is not null)
            {
                if (channels is null) return new(false, SubmissionReasons.ResultChannelUnavailable);
                try
                {
                    for (var i = 0; i < count; i++) slots.Add(channels.Reserve(channelId));
                }
                catch (InvalidOperationException error) { return new(false, error.Message); }
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            deadline.CancelAfter(timeout);
            response = await transport.SendProxyAsync(peer, "execute", request, deadline.Token);
            response.EnsureSuccessStatusCode();
            var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
            var admission = await ReadAsync<GameProgramResponseDto>(reader, deadline.Token);
            if (!admission.Accepted || channelId is null) return admission;
            if (admission.CommandIds is not { } ids || ids.Count != count || ids.Any(string.IsNullOrWhiteSpace) ||
                ids.Distinct().Count() != count || request.Command is { } command && ids[0] != command.CommandId)
                throw new IOException("Unexpected command IDs in proxy response.");

            // Keep the response and quota until execution, without delaying HTTP 202.
            streaming = true;
            _ = RelayAsync(response, reader, generation, ids.Zip(slots).ToDictionary(p => p.First, p => p.Second));
            return admission;
        }
        catch (Exception error) when (IsTransportError(error))
        {
            return new(false, SubmissionReasons.DeliveryUncertain);
        }
        finally
        {
            if (!streaming)
            {
                response?.Dispose();
                foreach (var slot in slots) slot.Dispose();
                capacity.Release();
            }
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
                if (result.GameId != gameId || result.Generation != generation || string.IsNullOrEmpty(result.CommandId) ||
                    !remaining.Remove(result.CommandId, out var slot))
                    throw new IOException("Unexpected proxy result.");
                slot.Publish(result);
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

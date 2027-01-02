using System.Text.Json;
using System.Text.Json.Serialization;
using SpaceBattle.Lib;

namespace SpaceBattle.Lib.Server;

public sealed record CommandRequestDto(string GameId, string Command, JsonElement Arguments, long Generation,
    string? CommandId = null, string? ResultChannelId = null);
public sealed record CommandAcceptedResponseDto(bool Accepted, string? Reason = null, string? CommandId = null);
public sealed record GameSnapshotDto(string GameId, long Generation, JsonElement State)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GameSessionSnapshotDto? Session { get; init; }
}
public sealed record ServerSnapshotDto(int FormatVersion, long Generation, IReadOnlyList<GameSnapshotDto> Games, IReadOnlyDictionary<string, string> Routes);

public interface ICommandRequestValidator { string? Validate(CommandRequestDto request); }

public sealed class CommandRequestValidator : ICommandRequestValidator
{
    private static readonly IReadOnlyList<(Func<CommandRequestDto, bool> Failed, string Message)> Rules =
    [
        (request => string.IsNullOrWhiteSpace(request.GameId), "GameId is required."),
        (request => string.IsNullOrWhiteSpace(request.Command), "Command is required."),
        (request => request.Generation < 0, "Generation must be non-negative."),
        (request => request.Arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null, "Arguments are required."),
        (request => request.ResultChannelId is not null &&
            (string.IsNullOrWhiteSpace(request.CommandId) || request.CommandId.Length > 128),
            "CommandId must contain 1 to 128 characters for a result channel.")
    ];

    public string? Validate(CommandRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Rules.Where(rule => rule.Failed(request)).Select(rule => rule.Message).FirstOrDefault();
    }
}

public interface IGameCommandFactory { ICommand Create(CommandRequestDto request); }
public interface IGameReceiverRegistry
{
    bool TryGet(string gameId, out ICommandReceiver receiver);
}

public sealed class CommandSubmissionService
{
    private readonly ICommandRequestValidator _validator;
    private readonly IGameCommandFactory _factory;
    private readonly IGameReceiverRegistry _registry;
    private readonly CommandResultTracking? _results;

    public CommandSubmissionService(ICommandRequestValidator validator, IGameCommandFactory factory,
        IGameReceiverRegistry registry, CommandResultTracking? results = null)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _results = results;
    }

    public AdmittedProgram SubmitProgram(IReadOnlyList<CommandRequestDto> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        Guard.Require(requests.Count > 0, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
        var id = requests[0].GameId;
        var steps = new List<AdmittedProgram.Step>(requests.Count);
        try
        {
            foreach (var request in requests)
            {
                Guard.Require(request.GameId == id, () => new InvalidOperationException(SubmissionReasons.InvalidArguments));
                var error = _validator.Validate(request);
                Guard.Require(error is null, () => new InvalidOperationException(error!));
                var (command, reservation) = AttachResultChannel(_factory.Create(request), request, request.ResultChannelId);
                steps.Add(new(request, command, reservation));
            }
            var found = _registry.TryGet(id, out var receiver);
            Guard.Require(found, () => new InvalidOperationException(SubmissionReasons.UnknownGame));
            var programs = receiver as IProgramReceiver;
            Guard.Require(programs is not null, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
            return new AdmittedProgram(steps, programs!.Begin(steps[0].Command, steps.Count));
        }
        catch
        {
            foreach (var step in steps) step.Result?.Dispose();
            throw;
        }
    }

    public CommandAcceptedResponseDto Submit(CommandRequestDto request)
    {
        var error = _validator.Validate(request);
        return Guard.Match(
            error is not null,
            () => new CommandAcceptedResponseDto(false, error, request.CommandId),
            () => SubmitValidated(request));
    }

    private CommandAcceptedResponseDto SubmitValidated(CommandRequestDto request)
    {
        var found = _registry.TryGet(request.GameId, out var receiver);
        return Guard.Match(
            !found,
            () => new CommandAcceptedResponseDto(false, "Unknown game.", request.CommandId),
            () => DispatchCommand(request, receiver));
    }

    private CommandAcceptedResponseDto DispatchCommand(CommandRequestDto request, ICommandReceiver receiver)
    {
        ICommandResultReservation? reservation = null;
        bool accepted = false;
        try
        {
            var (command, trackedReservation) = AttachResultChannel(_factory.Create(request), request, request.ResultChannelId);
            reservation = trackedReservation;
            receiver.Receive(command);
            accepted = true;
            return new(true, CommandId: request.CommandId);
        }
        catch (InvalidOperationException exception)
        {
            return new(false, exception.Message, request.CommandId);
        }
        finally
        {
            Guard.When(!accepted, () => reservation?.Dispose());
        }
    }

    private (ICommand Command, ICommandResultReservation? Reservation) AttachResultChannel(
        ICommand command, CommandRequestDto request, string? channelId) =>
        Guard.Match(
            channelId is null,
            () => (command, (ICommandResultReservation?)null),
            () =>
            {
                Guard.Require(_results is not null, () => new InvalidOperationException(SubmissionReasons.ResultChannelUnavailable));
                var reservation = _results!.Reserve(channelId!);
                try
                {
                    return (_results.Track(command, request, reservation), reservation);
                }
                catch
                {
                    reservation.Dispose();
                    throw;
                }
            });
}

public sealed class JsonServerSnapshotSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Serialize(ServerSnapshotDto snapshot) => JsonSerializer.Serialize(snapshot ?? throw new ArgumentNullException(nameof(snapshot)), Options);
    public ServerSnapshotDto Deserialize(string json)
    {
        Guard.Reject(string.IsNullOrWhiteSpace(json), () => new ArgumentException("Snapshot JSON is required.", nameof(json)));
        return JsonSerializer.Deserialize<ServerSnapshotDto>(json, Options) ?? throw new ArgumentException("Snapshot JSON is invalid.", nameof(json));
    }
}





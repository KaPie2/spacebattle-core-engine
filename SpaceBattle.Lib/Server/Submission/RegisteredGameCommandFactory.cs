namespace SpaceBattle.Lib.Server;

/// <summary>Prepares a command without accessing mutable game state on the submitting thread.</summary>
public sealed class RegisteredGameCommandFactory : IGameCommandFactory
{
    private readonly IReadOnlyDictionary<string, Func<CommandRequestDto, ICommand>> _factories;

    public RegisteredGameCommandFactory(IReadOnlyDictionary<string, Func<CommandRequestDto, ICommand>> factories)
    {
        _factories = new Dictionary<string, Func<CommandRequestDto, ICommand>>(factories, StringComparer.Ordinal);
    }

    public ICommand Create(CommandRequestDto request)
    {
        Guard.Require(_factories.TryGetValue(request.Command, out var factory),
            () => new InvalidOperationException(SubmissionReasons.UnknownCommand));

        // The registered factory validates arguments now and returns a command which
        // resolves game dependencies only when executed inside the game's scope.
        return factory!(request);
    }
}

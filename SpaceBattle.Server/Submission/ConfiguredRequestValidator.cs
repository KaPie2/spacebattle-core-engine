using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class ConfiguredRequestValidator : ICommandRequestValidator
{
    private readonly CommandRequestValidator _basic = new();
    private readonly IReadOnlyDictionary<string, long> _generations;

    public ConfiguredRequestValidator(IEnumerable<GameOptions> games) =>
        _generations = games.ToDictionary(game => game.Id, game => game.Generation, StringComparer.Ordinal);

    public string? Validate(CommandRequestDto request)
    {
        var error = _basic.Validate(request);
        if (error is not null) return error;
        return _generations.TryGetValue(request.GameId, out var generation) && generation != request.Generation
            ? SubmissionReasons.StaleGeneration : null;
    }
}

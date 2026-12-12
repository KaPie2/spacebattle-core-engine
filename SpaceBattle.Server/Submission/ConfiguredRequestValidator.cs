using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class ConfiguredRequestValidator : ICommandRequestValidator
{
    private readonly CommandRequestValidator _basic = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _generations;

    public ConfiguredRequestValidator(IEnumerable<GameOptions> games) =>
        _generations = new(games.ToDictionary(game => game.Id, game => game.Generation, StringComparer.Ordinal));

    public void AddGame(string id, long generation) => _generations[id] = generation;

    public string? Validate(CommandRequestDto request)
    {
        var error = _basic.Validate(request);
        if (error is not null) return error;
        return _generations.TryGetValue(request.GameId, out var generation) && generation != request.Generation
            ? SubmissionReasons.StaleGeneration : null;
    }
}

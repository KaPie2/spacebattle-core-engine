namespace SpaceBattle.Lib.Server;

public sealed record GameSession(string Id, object Scope, ScheduledGame? RestoredGame = null, string? WorkerId = null, Action<string>? Publish = null);

public sealed class ScopedGameCommand(IGameScopeFactory scopes, object scope, ICommand command) : ICommand
{
    public void Execute() => scopes.Execute(scope, command);
}

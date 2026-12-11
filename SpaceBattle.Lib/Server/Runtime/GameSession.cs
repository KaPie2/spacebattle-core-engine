namespace SpaceBattle.Lib.Server;

public sealed record GameSession(string Id, object Scope);

public sealed class ScopedGameCommand(IGameScopeFactory scopes, object scope, ICommand command) : ICommand
{
    public void Execute() => scopes.Execute(scope, command);
}

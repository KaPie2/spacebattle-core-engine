namespace SpaceBattle.Lib.Server;

public sealed record GameSession(string Id, object Scope)
{
    public string? WorkerId { get; init; }
}

public sealed class ScopedGameCommand(IGameScopeFactory scopes, object scope, ICommand command) : ICommand
{
    public void Execute() => scopes.Execute(scope, command);
}

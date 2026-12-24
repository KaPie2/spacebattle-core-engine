using System.Text.Json;
using App;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;
using ICommand = SpaceBattle.Lib.ICommand;

namespace SpaceBattle.Server;

/// <summary>Creates configured game sessions and the allowed network command factories.</summary>
public sealed class ConfiguredGameFactory
{
    private readonly IGameScopeFactory _scopes;
    private readonly Action<string> _log;
    private readonly Dictionary<string, HashSet<string>> _objectIds = new(StringComparer.Ordinal);

    public ConfiguredGameFactory(IGameScopeFactory scopes, Action<string> log)
    {
        _scopes = scopes;
        _log = log;
    }

    public GameSession Create(GameOptions options)
    {
        var objects = options.Objects.ToDictionary(item => item.Id,
            item => (IDictionary<string, object>)new Dictionary<string, object>
            {
                ["Position"] = new NVector(item.Position),
                ["Velocity"] = new NVector(item.Velocity)
            }, StringComparer.Ordinal);
        _objectIds.Add(options.Id, objects.Keys.ToHashSet(StringComparer.Ordinal));
        var scope = _scopes.Create();
        _scopes.Execute(scope, new CallbackCommand(() =>
        {
            new RegisterAdapterCommand<IMovingObject>().Execute();
            new RegisterIoCDependencyMoveCommand().Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Position"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Velocity"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
                (Func<object[], object>)(args => new CallbackCommand(() =>
                    ((IDictionary<string, object>)args[0])["Position"] = (NVector)args[1]))).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "Game.Object",
                (Func<object[], object>)(args => objects[(string)args[0]])).Execute();
        }));
        return new GameSession(options.Id, scope);
    }

    public IGameCommandFactory CreateCommandFactory() => new RegisteredGameCommandFactory(
        new Dictionary<string, Func<CommandRequestDto, ICommand>>(StringComparer.Ordinal)
        {
            ["Move"] = PrepareMove
        });

    private ICommand PrepareMove(CommandRequestDto request)
    {
        if (request.Arguments.ValueKind != JsonValueKind.Object ||
            !request.Arguments.TryGetProperty("objectId", out var value) ||
            value.ValueKind != JsonValueKind.String || value.GetString() is not { } objectId ||
            !_objectIds[request.GameId].Contains(objectId))
            throw new InvalidOperationException(SubmissionReasons.InvalidArguments);

        // Only immutable IDs cross the HTTP/worker boundary. IoC is accessed during Execute.
        return new CallbackCommand(() =>
        {
            var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", objectId);
            Ioc.Resolve<ICommand>("Commands.MoveCommand", obj).Execute();
            var position = (NVector)obj["Position"];
            _log($"Executed Move: game={request.GameId}, object={objectId}, commandId={request.CommandId}, " +
                $"position=[{string.Join(",", Enumerable.Range(0, position.Size).Select(index => position[index]))}]");
        });
    }

    private sealed class CallbackCommand(Action action) : ICommand, App.ICommand
    {
        public void Execute() => action();
    }
}

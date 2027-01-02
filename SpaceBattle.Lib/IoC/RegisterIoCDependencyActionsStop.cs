using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyActionsStop : ICommand
{
    private static readonly IReadOnlyList<Func<IDictionary<string, object>, ICommand?>> StopResolvers =
        new List<Func<IDictionary<string, object>, ICommand?>>
        {
            order => order.TryGetValue("descriptor", out var handle) && handle is ICommandInjectable descriptor
                ? new StopCommand(descriptor)
                : null,
            order => order.TryGetValue("obj", out var obj) && obj is ICommandInjectable injectable
                ? new StopCommand(injectable)
                : null,
            order => order.TryGetValue("actionId", out var value) && value is string id && !string.IsNullOrWhiteSpace(id)
                ? Ioc.Resolve<ICommand>("Actions.StopById", id)
                : null
        };

    public void Execute()
    {
        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Actions.Stop",
            (Func<object[], object>)(args =>
            {
                var order = (IDictionary<string, object>)args[0];
                return StopResolvers
                    .Select(resolve => resolve(order))
                    .FirstOrDefault(command => command is not null)
                    ?? throw new KeyNotFoundException("Expected an action descriptor or actionId.");
            })
        ).Execute();
    }
}

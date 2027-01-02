using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyActionsStop : ICommand
{
    public void Execute()
    {
        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Actions.Stop",
            (Func<object[], object>)(args =>
            {
                var order = (IDictionary<string, object>)args[0];

                if (order.TryGetValue("descriptor", out var handle) && handle is ICommandInjectable descriptor)
                    return new StopCommand(descriptor);
                if (order.TryGetValue("obj", out var obj) && obj is ICommandInjectable injectable)
                    return new StopCommand(injectable);
                if (order.TryGetValue("actionId", out var value) && value is string id && !string.IsNullOrWhiteSpace(id))
                    return Ioc.Resolve<ICommand>("Actions.StopById", id);
                throw new KeyNotFoundException("Expected an action descriptor or actionId.");
            })
        ).Execute();
    }
}

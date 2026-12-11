using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyActionsStop : ICommand
{
    public void Execute()
    {
        var descriptors = ActionDescriptorsRegistry.GetOrRegister();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Actions.Stop",
            (object[] args) =>
            {
                var order = (IDictionary<string, object>)args[0];

                if (order.TryGetValue("obj", out var obj) && obj is ICommandInjectable injectable)
                {
                    return new StopCommand(injectable);
                }

                if (order.TryGetValue("descriptor", out var descriptorObj) && descriptorObj is ICommandInjectable descriptor)
                {
                    return new StopCommand(descriptor);
                }

                if (order.TryGetValue("actionId", out var idObj) && idObj is string actionId &&
                    descriptors.TryGetValue(actionId, out var registered))
                {
                    return new StopCommand(registered);
                }

                throw new KeyNotFoundException("В заказе на остановку не найден дескриптор длительного действия.");
            }
        ).Execute();
    }
}

using System.Collections.Concurrent;
using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyActionsStart : ICommand
{
    public void Execute()
    {
        var descriptors = ActionDescriptorsRegistry.GetOrRegister();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Actions.Start",
            (object[] args) =>
            {
                var order = (IDictionary<string, object>)args[0];
                var operation = (string)order["operation"];
                var obj = order["obj"];

                var receiver = Ioc.Resolve<ICommandReceiver>("Game.CommandReceiver");
                var command = Ioc.Resolve<ICommand>($"Commands.{operation}", obj);

                var injectable = new CommandInjectableCommand();
                var repeatSend = Ioc.Resolve<ICommand>("Commands.Send", injectable, receiver);
                injectable.Inject(new MacroCommand(new[] { command, repeatSend }));

                order["descriptor"] = injectable;
                if (order.TryGetValue("actionId", out var idObj) && idObj is string actionId && !string.IsNullOrWhiteSpace(actionId))
                {
                    descriptors[actionId] = injectable;
                }

                return Ioc.Resolve<ICommand>("Commands.Send", injectable, receiver);
            }
        ).Execute();
    }
}

internal static class ActionDescriptorsRegistry
{
    public static ConcurrentDictionary<string, ICommandInjectable> GetOrRegister()
    {
        try
        {
            return Ioc.Resolve<ConcurrentDictionary<string, ICommandInjectable>>("Actions.Descriptors");
        }
        catch
        {
            var descriptors = new ConcurrentDictionary<string, ICommandInjectable>(StringComparer.Ordinal);
            Ioc.Resolve<App.ICommand>(
                "IoC.Register",
                "Actions.Descriptors",
                (Func<object[], object>)(_ => descriptors)
            ).Execute();
            return descriptors;
        }
    }
}

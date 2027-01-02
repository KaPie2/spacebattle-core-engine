using System.Collections.Concurrent;
using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyActionsStart : ICommand
{
    public void Execute()
    {
        var active = new ConcurrentDictionary<string, ICommandInjectable>(StringComparer.Ordinal);
        Ioc.Resolve<App.ICommand>("IoC.Register", "Actions.StopById",
            (Func<object[], object>)(args => active.TryGetValue((string)args[0], out var action)
                ? new StopCommand(action)
                : new EmptyCommand())).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Actions.Start",
            (object[] args) =>
            {
                var order = (IDictionary<string, object>)args[0];
                var operation = (string)order["operation"];
                var obj = order["obj"];

                var named = order.TryGetValue("actionId", out var value);
                var id = value as string;
                if (named && string.IsNullOrWhiteSpace(id))
                    throw new ArgumentException("Expected a non-empty actionId.");
                var receiver = Ioc.Resolve<ICommandReceiver>("Game.CommandReceiver");
                var command = Ioc.Resolve<ICommand>($"Commands.{operation}", obj);
                var action = new ContinuousAction(id, active);
                var start = action.Prepare(command, receiver);
                order["descriptor"] = action;
                return start;
            }
        ).Execute();
    }
}

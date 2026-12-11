using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyThreadStopCommands : ICommand
{
    public void Execute()
    {
        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Commands.HardStop",
            (object[] args) => new HardStopCommand((GameThread)args[0])
        ).Execute();

        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Commands.SoftStop",
            (object[] args) =>
            {
                var thread = (GameThread)args[0];
                var handler = args.Length > 1 ? (Func<ICommand, Exception, ICommand>?)args[1] : null;
                return new SoftStopCommand(thread, handler);
            }
        ).Execute();
    }
}

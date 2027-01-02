using App;

namespace SpaceBattle.Lib;

public class RegisterIoCDependencyBurnFuelCommand : ICommand
{
    public void Execute()
    {
        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Commands.BurnFuel",
            (object[] args) => args[0] switch
            {
                IFuelable fuelable => new BurnFuelCommand(fuelable),
                IDictionary<string, object> bag => new BurnFuelCommand(Ioc.Resolve<IFuelable>("Adapters.IFuelable", bag)),
                _ => throw new InvalidCastException("Expected IFuelable or property dictionary.")
            }
        ).Execute();
    }
}

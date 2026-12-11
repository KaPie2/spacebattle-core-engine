namespace SpaceBattle.Lib;

public class CommandInjectableCommand : ICommand, ICommandInjectable
{
    private volatile ICommand? _command;

    public void Inject(ICommand command)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
    }

    public void Execute()
    {
        (_command ?? throw new InvalidOperationException()).Execute();
    }
}

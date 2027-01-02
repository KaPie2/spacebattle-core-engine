using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

public class ExceptionHandlerRouter
{
    private readonly ConcurrentDictionary<(Type CommandType, Type ExceptionType), Func<ICommand, Exception, ICommand>> _routes = new();

    public void Register(Type commandType, Type exceptionType, Func<ICommand, Exception, ICommand> handlerFactory)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        ArgumentNullException.ThrowIfNull(exceptionType);
        _routes[(commandType, exceptionType)] = handlerFactory ?? throw new ArgumentNullException(nameof(handlerFactory));
    }

    public ICommand Handle(ICommand command, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(exception);

        var commandTypes = GetTypeHierarchy(command.GetType());
        var exceptionTypes = GetTypeHierarchy(exception.GetType());

        var handlerFactory = (
            from cmdType in commandTypes
            from exType in exceptionTypes
            let key = (cmdType, exType)
            where _routes.ContainsKey(key)
            select _routes[key])
            .FirstOrDefault();

        return handlerFactory is not null
            ? handlerFactory(command, exception)
            : new LogExceptionCommand(command, exception);
    }

    private static List<Type> GetTypeHierarchy(Type type) =>
        BaseTypes(type)
            .Concat(type.GetInterfaces())
            .Append(typeof(object))
            .Distinct()
            .ToList();

    private static IEnumerable<Type> BaseTypes(Type? current)
    {
        while (current is not null && current != typeof(object))
        {
            yield return current;
            current = current.BaseType;
        }
    }
}

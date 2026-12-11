using App;
using App.Scopes;

namespace SpaceBattle.Lib.Tests;

public sealed class IoCTestFixture
{
    public IoCTestFixture()
    {
        new InitCommand().Execute();
    }
}

[CollectionDefinition(Name)]
public sealed class IoCTestCollection : ICollectionFixture<IoCTestFixture>
{
    public const string Name = "IoC";
}

internal sealed class IoCTestScope : IDisposable
{
    private IoCTestScope()
    {
        new InitCommand().Execute();
        Clear();
        var scope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope).Execute();
    }

    public static IoCTestScope Enter() => new();

    public static void Clear()
    {
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    public void Dispose() => Clear();
}

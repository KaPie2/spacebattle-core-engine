using System;
using System.Collections.Generic;
using App;
using Xunit;
using SpaceBattle.Lib;

namespace SpaceBattle.Lib.Tests;

[Collection(IoCTestCollection.Name)]
public class RegisterAdapterCommandTests : IDisposable
{
    private readonly IoCTestScope _scope;

    public RegisterAdapterCommandTests()
    {
        // инициализация скоупов и установка тестового контекста
        _scope = IoCTestScope.Enter();
    }

    [Fact]
    public void RegisterAdapterCommand_RegistersInIoC_AndCreatesViaResolve()
    {
        // arrange (подготовка команды регистрации адаптера и зависимости скорости)
        var command = new RegisterAdapterCommand<IMovingObject>();
        var state = new Dictionary<string, object>();

        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get", (object[] args) => new NVector(1, 2)).Execute();

        // act (выполнение регистрации)
        command.Execute();

        // assert (проверка разрешения по основному контракту)
        var adapter = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", state);
        Assert.NotNull(adapter);
        Assert.IsAssignableFrom<IMovingObject>(adapter);
        var registrationType = adapter.GetType().Assembly.GetType(
            "SpaceBattle.Lib.Generated.MovingObjectAdapterRegistrationCommand",
            throwOnError: true
        );
        Assert.True(typeof(ICommand).IsAssignableFrom(registrationType));

        // assert (проверка разрешения свойства скорости)
        var velocity = adapter.Velocity;
        Assert.Equal(new NVector(1, 2), velocity);

        // assert (проверка разрешения исходного кода сгенерированного адаптера)
        var source = Ioc.Resolve<string>("Adapters.Source.IMovingObject");
        Assert.Contains("MovingObjectAdapter", source);
    }

    [Fact]
    public void RegisterAdapterCommand_AdapterReadsAndWritesPositionInSourceDictionary()
    {
        var initialPosition = new NVector(1, 2);
        var updatedPosition = new NVector(5, 7);
        var state = new Dictionary<string, object> { ["Position"] = initialPosition };

        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
            (object[] args) => ((IDictionary<string, object>)args[0])["Position"]).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
            (object[] args) => new SetPositionCommand((IDictionary<string, object>)args[0], (NVector)args[1])).Execute();

        new RegisterAdapterCommand<IMovingObject>().Execute();
        var adapter = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", state);

        Assert.Equal(initialPosition, adapter.Position);

        adapter.Position = updatedPosition;

        Assert.Equal(updatedPosition, (NVector)state["Position"]);
        Assert.Equal(updatedPosition, adapter.Position);
    }

    [Fact]
    public void RegisterAdapterCommand_RegistersCustomStrategy_FromAdapterAttribute()
    {
        // arrange (подготовка команды регистрации для интерфейса с кастомным атрибутом)
        var command = new RegisterAdapterCommand<ICalculatedMovingObject>();
        var state = new Dictionary<string, object>();

        // act (выполнение регистрации)
        command.Execute();

        // assert (проверка автоматической регистрации стратегии из атрибута)
        var adapter = Ioc.Resolve<ICalculatedMovingObject>("Adapters.ICalculatedMovingObject", state);
        Assert.NotNull(adapter);
        Assert.Equal(new NVector(2, -5), adapter.Velocity);
    }

    [Fact]
    public void RegisterAdapterCommand_RegistersInheritedAttributeStrategy()
    {
        new RegisterAdapterCommand<IInheritedCalculatedMovingObject>().Execute();

        var adapter = Ioc.Resolve<IInheritedCalculatedMovingObject>(
            "Adapters.IInheritedCalculatedMovingObject",
            new Dictionary<string, object>()
        );

        Assert.Equal(new NVector(2, -5), adapter.Velocity);
    }

    [Fact]
    public void RegisterAdapterCommand_AcceptsCustomTemplateWithInlineFactory()
    {
        const string adapterTemplate = """
            using System.Collections.Generic;
            using App;
            using SpaceBattle.Lib;

            namespace SpaceBattle.Lib.Generated;

            public class {{AdapterClassName}} : {{InterfaceName}}
            {
                private readonly IDictionary<string, object> _obj;

                public {{AdapterClassName}}(IDictionary<string, object> obj) => _obj = obj;

            {{Properties}}
            }

            public class {{FactoryClassName}} : IAdapterFactory<{{InterfaceName}}>
            {
                public {{InterfaceName}} Create(IDictionary<string, object> obj) => new {{AdapterClassName}}(obj);
            }
            """;
        Ioc.Resolve<App.ICommand>("IoC.Register", "Adapters.Template", (object[] _) => adapterTemplate).Execute();

        new RegisterAdapterCommand<IMovingObject>().Execute();

        var adapter = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", new Dictionary<string, object>());
        Assert.IsAssignableFrom<IMovingObject>(adapter);
    }

    [Fact]
    public void RegisterAdapterCommand_ReusesCompiledTypeAcrossScopes_AndIsolatesScopeDependencies()
    {
        var scope1 = Ioc.Resolve<object>("IoC.Scope.Create");
        var scope2 = Ioc.Resolve<object>("IoC.Scope.Create");
        Type typeInScope1;
        Type typeInScope2;

        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope1).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
            (object[] args) => (NVector)((IDictionary<string, object>)args[0])["PosA"]).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
            (object[] args) => new SetKeyCommand((IDictionary<string, object>)args[0], "PosA", (NVector)args[1])).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
            (object[] _) => new NVector(1, 0)).Execute();
        new RegisterAdapterCommand<IMovingObject>().Execute();

        var adapter1A = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", new Dictionary<string, object> { ["PosA"] = new NVector(1, 1) });
        var adapter1B = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", new Dictionary<string, object> { ["PosA"] = new NVector(2, 2) });
        typeInScope1 = adapter1A.GetType();
        Assert.Same(typeInScope1, adapter1B.GetType());
        Assert.NotSame(adapter1A, adapter1B);
        Assert.Equal(new NVector(1, 1), adapter1A.Position);
        Assert.Equal(new NVector(2, 2), adapter1B.Position);
        adapter1A.Position = new NVector(9, 9);
        Assert.Equal(new NVector(9, 9), adapter1A.Position);
        Assert.Equal(new NVector(2, 2), adapter1B.Position);

        var assembliesBeforeScope2 = CountDynamicAdapterAssemblies();

        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope2).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
            (object[] args) => (NVector)((IDictionary<string, object>)args[0])["PosB"]).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
            (object[] args) => new SetKeyCommand((IDictionary<string, object>)args[0], "PosB", (NVector)args[1])).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
            (object[] _) => new NVector(-3, 4)).Execute();
        new RegisterAdapterCommand<IMovingObject>().Execute();

        var state2 = new Dictionary<string, object> { ["PosB"] = new NVector(5, 6) };
        var adapter2 = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", state2);
        typeInScope2 = adapter2.GetType();

        Assert.Same(typeInScope1, typeInScope2);
        Assert.Same(typeInScope1.Assembly, typeInScope2.Assembly);
        Assert.Equal(assembliesBeforeScope2, CountDynamicAdapterAssemblies());
        Assert.Equal(new NVector(5, 6), adapter2.Position);
        Assert.Equal(new NVector(-3, 4), adapter2.Velocity);
        adapter2.Position = new NVector(8, 8);
        Assert.Equal(new NVector(8, 8), (NVector)state2["PosB"]);
    }

    [Fact]
    public void RegisterAdapterCommand_ReusesCacheAcrossRepeatedTransfers_AndSeparatesDifferentTemplates()
    {
        new RegisterAdapterCommand<IMovingObject>().Execute();
        var defaultType = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", new Dictionary<string, object>()).GetType();
        var assembliesBaseline = CountDynamicAdapterAssemblies();

        for (var i = 0; i < 20; i++)
        {
            var transferScope = Ioc.Resolve<object>("IoC.Scope.Create");
            Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", transferScope).Execute();
            new RegisterAdapterCommand<IMovingObject>().Execute();
            var transferred = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", new Dictionary<string, object>());
            Assert.Same(defaultType, transferred.GetType());
        }

        Assert.Equal(assembliesBaseline, CountDynamicAdapterAssemblies());

        var customScope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", customScope).Execute();
        const string customTemplate = """
            using System.Collections.Generic;
            using App;
            using SpaceBattle.Lib;

            namespace SpaceBattle.Lib.Generated;

            public class {{AdapterClassName}} : {{InterfaceName}}
            {
                private readonly IDictionary<string, object> _obj;
                public string Marker => "custom";
                public {{AdapterClassName}}(IDictionary<string, object> obj) => _obj = obj;
            {{Properties}}
            }

            public class {{FactoryClassName}} : IAdapterFactory<{{InterfaceName}}>
            {
                public {{InterfaceName}} Create(IDictionary<string, object> obj) => new {{AdapterClassName}}(obj);
            }
            """;
        Ioc.Resolve<App.ICommand>("IoC.Register", "Adapters.Template", (object[] _) => customTemplate).Execute();
        new RegisterAdapterCommand<IMovingObject>().Execute();

        var customAdapter = Ioc.Resolve<IMovingObject>("Adapters.IMovingObject", new Dictionary<string, object>());
        Assert.NotSame(defaultType, customAdapter.GetType());
        Assert.Contains("Marker", Ioc.Resolve<string>("Adapters.Source.IMovingObject"));
    }

    [Fact]
    public void RegisterAdapterCommand_ExecutesWriteOnlyAndGenericProperties_AndRejectsUnsupportedSignatures()
    {
        var state = new Dictionary<string, object>();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IWriteAndGenericObject.Tags.Get",
            (object[] args) => (IReadOnlyList<int>)((IDictionary<string, object>)args[0])["Tags"]).Execute();
        Ioc.Resolve<App.ICommand>("IoC.Register", "IWriteAndGenericObject.Sink.Set",
            (object[] args) => new SetIntCommand((IDictionary<string, object>)args[0], "Sink", (int)args[1])).Execute();

        new RegisterAdapterCommand<IWriteAndGenericObject>().Execute();
        state["Tags"] = new[] { 3, 7, 11 };

        var adapter = Ioc.Resolve<IWriteAndGenericObject>("Adapters.IWriteAndGenericObject", state);
        Assert.Equal(new[] { 3, 7, 11 }, adapter.Tags);
        adapter.Sink = 42;
        Assert.Equal(42, (int)state["Sink"]);

        Assert.Throws<ArgumentNullException>(() => new AdapterCodeGenerator().Generate(null!));
        Assert.Throws<NotSupportedException>(() => new RegisterAdapterCommand<IMethodInterface>().Execute());
        Assert.Throws<NotSupportedException>(() => new RegisterAdapterCommand<IIndexerInterface>().Execute());
        Assert.Throws<NotSupportedException>(() => new RegisterAdapterCommand<IEventInterface>().Execute());
        Assert.Throws<NotSupportedException>(() => new RegisterAdapterCommand<IInitPropertyInterface>().Execute());
        Assert.Throws<NotSupportedException>(() => new AdapterCodeGenerator().Generate(typeof(IAdapterFactory<>)));
    }

    [Fact]
    public void RegisterAdapterCommand_ExecutesArrayProperty_AndGenerateToFileCreatesMissingDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"sb-adapter-{Guid.NewGuid():N}");
        var targetFile = Path.Combine(tempRoot, "nested", "ArrayAdapter.txt");
        try
        {
            var source = new AdapterCodeGenerator().GenerateToFile(typeof(IArrayPropertyObject), targetFile);
            Assert.True(File.Exists(targetFile));
            Assert.Contains("System.Int32[]", source);

            var bag = new Dictionary<string, object>();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IArrayPropertyObject.Values.Get",
                (object[] args) => (int[])((IDictionary<string, object>)args[0])["Values"]).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IArrayPropertyObject.Values.Set",
                (object[] args) => new SetIntArrayCommand((IDictionary<string, object>)args[0], "Values", (int[])args[1])).Execute();

            new RegisterAdapterCommand<IArrayPropertyObject>().Execute();
            var adapter = Ioc.Resolve<IArrayPropertyObject>("Adapters.IArrayPropertyObject", bag);
            adapter.Values = new[] { 4, 8 };
            Assert.Equal(new[] { 4, 8 }, adapter.Values);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void AdapterRegistrationCache_CapsEntriesAtMaxEntries()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdapterRegistrationCache(0));
        const int cap = 8;
        var cache = new AdapterRegistrationCache(cap);
        var compileCount = 0;

        for (var i = 0; i < cap + 5; i++)
        {
            var suffix = $"Entry_{i}";
            cache.GetOrCompile(
                typeof(IMovingObject),
                $"adapter:{suffix}",
                $"registration:{suffix}",
                () =>
                {
                    compileCount++;
                    return typeof(IMovingObject);
                });
        }

        Assert.Equal(cap, cache.EntryCount);
        Assert.Equal(cap + 5, compileCount);

        cache.GetOrCompile(
            typeof(IMovingObject),
            $"adapter:Entry_{cap + 4}",
            $"registration:Entry_{cap + 4}",
            () =>
            {
                compileCount++;
                return typeof(IMovingObject);
            });

        Assert.Equal(cap + 5, compileCount);
    }

    private static int CountDynamicAdapterAssemblies() =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Count(assembly => assembly.GetName().Name?.StartsWith("DynamicAdapter_", StringComparison.Ordinal) == true);

    private sealed class SetPositionCommand(IDictionary<string, object> state, NVector position) : App.ICommand
    {
        public void Execute() => state["Position"] = position;
    }

    private sealed class SetKeyCommand(IDictionary<string, object> state, string key, NVector value) : App.ICommand
    {
        public void Execute() => state[key] = value;
    }

    private sealed class SetIntCommand(IDictionary<string, object> state, string key, int value) : App.ICommand
    {
        public void Execute() => state[key] = value;
    }

    private sealed class SetIntArrayCommand(IDictionary<string, object> state, string key, int[] value) : App.ICommand
    {
        public void Execute() => state[key] = value;
    }

    public void Dispose() => _scope.Dispose();
}

public interface IInheritedCalculatedMovingObject : ICalculatedMovingObject { }

public interface IWriteAndGenericObject
{
    IReadOnlyList<int> Tags { get; }
    int Sink { set; }
}

public interface IArrayPropertyObject
{
    int[] Values { get; set; }
}

public interface IMethodInterface
{
    int Compute(int value);
}

public interface IIndexerInterface
{
    int this[int index] { get; set; }
}

public interface IEventInterface
{
    event EventHandler? Changed;
}

public interface IInitPropertyInterface
{
    int Id { get; init; }
}

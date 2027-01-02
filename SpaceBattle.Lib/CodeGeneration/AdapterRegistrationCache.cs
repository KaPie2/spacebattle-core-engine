namespace SpaceBattle.Lib;

internal sealed class AdapterRegistrationCache(int maxEntries = AdapterRegistrationCache.DefaultMaxEntries)
{
    internal const int DefaultMaxEntries = 256;

    internal static AdapterRegistrationCache Shared { get; } = new();

    private sealed record AdapterCompilationKey(Type InterfaceType, string AdapterSource, string RegistrationSource);

    private readonly object _gate = new();
    private readonly Dictionary<AdapterCompilationKey, Type> _entries = new();
    private readonly Queue<AdapterCompilationKey> _order = new();
    private readonly int _maxEntries = maxEntries > 0
        ? maxEntries
        : throw new ArgumentOutOfRangeException(nameof(maxEntries), "Размер кэша должен быть положительным.");

    internal int EntryCount
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    internal Type GetOrCompile(
        Type interfaceType,
        string adapterSource,
        string registrationSource,
        Func<Type> compile)
    {
        var key = new AdapterCompilationKey(interfaceType, adapterSource, registrationSource);
        lock (_gate)
        {
            return _entries.TryGetValue(key, out var cached)
                ? cached
                : StoreLocked(key, compile());
        }
    }

    private Type StoreLocked(AdapterCompilationKey key, Type compiled)
    {
        while (_entries.Count >= _maxEntries && _order.TryDequeue(out var oldest))
        {
            _entries.Remove(oldest);
        }

        _entries[key] = compiled;
        _order.Enqueue(key);
        return compiled;
    }
}

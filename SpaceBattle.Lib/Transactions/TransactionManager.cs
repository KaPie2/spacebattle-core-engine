namespace SpaceBattle.Lib;

public class TransactionManager : ITransactionManager
{
    private IDictionary<string, object>? _target;
    private readonly Dictionary<string, object> _pendingUpdates = new();
    private bool _inTransaction;

    public bool InTransaction => _inTransaction;
    public IDictionary<string, object>? Target => _target;
    public IReadOnlyDictionary<string, object> PendingUpdates => _pendingUpdates;

    public void BeginTransaction(IDictionary<string, object> obj)
    {
        _target = obj ?? throw new ArgumentNullException(nameof(obj));
        _pendingUpdates.Clear();
        _inTransaction = true;
    }

    public void SetProperty(string key, object value)
    {
        if (!_inTransaction)
        {
            throw new InvalidOperationException("Транзакция не открыта.");
        }

        if (key is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        _pendingUpdates[key] = value;
    }

    public T GetProperty<T>(string key)
    {
        if (key is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        if (_inTransaction && _pendingUpdates.TryGetValue(key, out var pendingVal))
        {
            return (T)pendingVal;
        }

        if (_target != null && _target.TryGetValue(key, out var actualVal))
        {
            return (T)actualVal;
        }

        throw new KeyNotFoundException($"Свойство {key} не найдено.");
    }

    public void Commit()
    {
        if (!_inTransaction || _target == null)
        {
            return;
        }

        var undo = new Stack<(string Key, bool Existed, object? Value)>(_pendingUpdates.Count);
        try
        {
            foreach (var (key, value) in _pendingUpdates)
            {
                var existed = _target.TryGetValue(key, out var previous);
                // A custom setter can throw after changing the value.
                undo.Push((key, existed, previous));
                _target[key] = value;
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var (key, existed, previous) in undo)
            {
                try
                {
                    Restore(_target, key, existed, previous);
                }
                catch (Exception restoreFailure)
                {
                    errors.Add(restoreFailure);
                }
            }

            if (errors.Count > 1)
            {
                throw new AggregateException("Не удалось полностью восстановить состояние.", errors);
            }

            throw;
        }
        finally
        {
            ClearTransaction();
        }
    }

    private static void Restore(IDictionary<string, object> target, string key, bool existed, object? previous)
    {
        var present = target.TryGetValue(key, out var current);
        if (existed)
        {
            if (!present || !ReferenceEquals(current, previous))
            {
                target[key] = previous!;
            }
        }
        else if (present && !target.Remove(key))
        {
            throw new InvalidOperationException($"Не удалось удалить свойство {key}.");
        }
    }

    public void Rollback() => ClearTransaction();

    private void ClearTransaction()
    {
        _pendingUpdates.Clear();
        _inTransaction = false;
    }
}

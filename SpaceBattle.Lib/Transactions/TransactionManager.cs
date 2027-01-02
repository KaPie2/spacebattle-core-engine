namespace SpaceBattle.Lib;

public class TransactionManager : ITransactionManager
{
    private interface ITransactionState
    {
        bool InTransaction { get; }
        void SetProperty(TransactionManager owner, string key, object value);
        T GetProperty<T>(TransactionManager owner, string key);
        void Commit(TransactionManager owner);
        void Rollback(TransactionManager owner);
    }

    private sealed class IdleTransactionState : ITransactionState
    {
        public bool InTransaction => false;

        public void SetProperty(TransactionManager owner, string key, object value) =>
            throw new InvalidOperationException("Транзакция не открыта.");

        public T GetProperty<T>(TransactionManager owner, string key) =>
            owner._target is not null && owner._target.TryGetValue(key, out var actualVal)
                ? (T)actualVal
                : throw new KeyNotFoundException($"Свойство {key} не найдено.");

        public void Commit(TransactionManager owner) { }

        public void Rollback(TransactionManager owner) => owner.ResetToIdle();
    }

    private sealed class ActiveTransactionState : ITransactionState
    {
        public bool InTransaction => true;

        public void SetProperty(TransactionManager owner, string key, object value)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            owner._pendingUpdates[key] = value;
        }

        public T GetProperty<T>(TransactionManager owner, string key) =>
            owner._pendingUpdates.TryGetValue(key, out var pendingVal)
                ? (T)pendingVal
                : IdleState.GetProperty<T>(owner, key);

        public void Commit(TransactionManager owner)
        {
            var target = owner._target!;
            var undo = new Stack<Action>(owner._pendingUpdates.Count);
            try
            {
                foreach (var (key, value) in owner._pendingUpdates)
                {
                    Action step = target.TryGetValue(key, out var previous)
                        ? () => RestoreExisting(target, key, previous)
                        : () => RemoveAdded(target, key);
                    // A custom setter can throw after changing the value.
                    undo.Push(step);
                    target[key] = value;
                }
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                foreach (var undoStep in undo)
                {
                    try
                    {
                        undoStep();
                    }
                    catch (Exception restoreFailure)
                    {
                        errors.Add(restoreFailure);
                    }
                }

                if (errors.Count > 1)
                    throw new AggregateException("Не удалось полностью восстановить состояние.", errors);
                throw;
            }
            finally
            {
                owner.ResetToIdle();
            }
        }

        public void Rollback(TransactionManager owner) => owner.ResetToIdle();
    }

    private static readonly ITransactionState IdleState = new IdleTransactionState();
    private static readonly ITransactionState ActiveState = new ActiveTransactionState();

    private static void RestoreExisting(IDictionary<string, object> target, string key, object? previous)
    {
        if (!target.TryGetValue(key, out var current) || !ReferenceEquals(current, previous))
            target[key] = previous!;
    }

    private static void RemoveAdded(IDictionary<string, object> target, string key)
    {
        if (target.TryGetValue(key, out _) && !target.Remove(key))
            throw new InvalidOperationException($"Не удалось удалить свойство {key}.");
    }

    private IDictionary<string, object>? _target;
    private readonly Dictionary<string, object> _pendingUpdates = new();
    private ITransactionState _state = IdleState;

    public bool InTransaction => _state.InTransaction;
    public IDictionary<string, object>? Target => _target;
    public IReadOnlyDictionary<string, object> PendingUpdates => _pendingUpdates;

    public void BeginTransaction(IDictionary<string, object> obj)
    {
        _target = obj ?? throw new ArgumentNullException(nameof(obj));
        _pendingUpdates.Clear();
        _state = ActiveState;
    }

    public void SetProperty(string key, object value) => _state.SetProperty(this, key, value);

    public T GetProperty<T>(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _state.GetProperty<T>(this, key);
    }

    public void Commit() => _state.Commit(this);

    public void Rollback() => _state.Rollback(this);

    private void ResetToIdle()
    {
        _pendingUpdates.Clear();
        _state = IdleState;
    }
}

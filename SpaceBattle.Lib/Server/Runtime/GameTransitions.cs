namespace SpaceBattle.Lib.Server;

public sealed partial class GameServerRuntime
{
    private readonly Dictionary<string, IChange> _changes = new(StringComparer.Ordinal);

    public bool IsChanging(string id)
    {
        lock (_lifecycle) return _changes.ContainsKey(id);
    }

    // Admission and closing the route are one operation. Earlier work stays ahead
    // of the change, including commands already leased to an executor.
    public Task<T> ChangeAsync<T>(string id, Func<T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_lifecycle)
        {
            if (!_receivers.TryGetValue(id, out var receiver))
                throw new InvalidOperationException(SubmissionReasons.UnknownGame);
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var command = new ChangeCommand<T>(change, completion);
            receiver.Receive(command);
            _changes.Add(id, command);
            return completion.Task;
        }
    }

    private interface IChange : ICommand
    {
        void Complete();
        void Abort();
    }

    private sealed class ChangeCommand<T>(Func<T> change, TaskCompletionSource<T> completion) : IChange
    {
        private T _value = default!;
        private Exception? _error;

        public void Execute()
        {
            try { _value = change(); }
            catch (Exception error) { _error = error; }
        }

        public void Complete()
        {
            if (_error is null) completion.TrySetResult(_value);
            else completion.TrySetException(_error);
        }

        public void Abort() => completion.TrySetException(new InvalidOperationException(SubmissionReasons.ServerStopped));
    }
}

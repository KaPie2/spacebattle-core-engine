using System.Collections.Concurrent;

namespace SpaceBattle.Lib;

/// <summary>Fixed threads, one outstanding lease per executor; completions are consumed by the dispatcher.</summary>
public sealed class GameExecutorPool : IDisposable
{
    public sealed record Completion(int Executor, GameSlot Slot, Exception? Error);
    private readonly BlockingCollection<GameSlot>[] _mailboxes;
    private readonly Thread[] _threads;
    private readonly Queue<int> _available = new();
    private readonly ConcurrentQueue<Completion> _completed = new();
    private int _started;
    private int _busy;
    internal int Busy => Volatile.Read(ref _busy);
    private bool _disposed;

    public GameExecutorPool(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _mailboxes = Enumerable.Range(0, count).Select(_ => new BlockingCollection<GameSlot>(1)).ToArray();
        _threads = Enumerable.Range(0, count).Select(index => new Thread(() => Run(index))
        { IsBackground = true, Name = $"game-executor-{index + 1}" }).ToArray();
        for (int index = 0; index < count; index++) _available.Enqueue(index);
    }

    public bool HasAvailable => _available.Count > 0;

    public void Start()
    {
        try { while (_started < _threads.Length) { _threads[_started].Start(); _started++; } }
        catch { StopAndJoin(); throw; }
    }

    // Only the owning dispatcher calls Dispatch/TryComplete.
    public void Dispatch(GameSlot slot) => _mailboxes[_available.Dequeue()].Add(slot);

    public bool TryComplete(out Completion completion)
    {
        var completed = _completed.TryDequeue(out completion!);
        var executor = completed ? completion.Executor : -1;
        Guard.When(completed, () => _available.Enqueue(executor));
        return completed;
    }

    private void Run(int index)
    {
        foreach (var slot in _mailboxes[index].GetConsumingEnumerable())
        {
            Exception? failure = null;
            Interlocked.Increment(ref _busy);
            try { slot.Game.Execute(); }
            catch (Exception error) { failure = error; }
            finally
            {
                Interlocked.Decrement(ref _busy);
                _completed.Enqueue(new Completion(index, slot, failure));
            }
        }
    }

    public void StopAndJoin()
    {
        foreach (var mailbox in _mailboxes) mailbox.CompleteAdding();
        for (int index = 0; index < _started; index++) _threads[index].Join();
    }

    public void Dispose() =>
        Guard.When(!_disposed, () =>
        {
            StopAndJoin();
            foreach (var mailbox in _mailboxes) mailbox.Dispose();
            _disposed = true;
        });
}

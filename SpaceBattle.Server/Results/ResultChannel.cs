using System.Threading.Channels;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

/// <summary>Bounds reservations, buffered results and the in-flight send together.</summary>
public sealed class ResultChannel
{
    private readonly object _gate = new();
    private readonly int _capacity;
    private readonly Channel<CommandResultDto> _messages;
    private int _pending;
    private bool _closed;
    private bool _completed;
    private readonly TaskCompletionSource _abort = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal ResultChannel(string id, int capacity)
    {
        Id = id;
        _capacity = capacity;
        _messages = Channel.CreateBounded<CommandResultDto>(new BoundedChannelOptions(capacity)
        {
            // Close may discard buffered frames concurrently with the sender.
            SingleReader = false,
            AllowSynchronousContinuations = false
        });
    }

    public string Id { get; }
    public ChannelReader<CommandResultDto> Messages => _messages.Reader;
    public Task AbortRequested => _abort.Task;
    public Task Finished => _finished.Task;

    internal ICommandResultReservation Reserve()
    {
        lock (_gate)
        {
            if (_closed || _completed) throw new InvalidOperationException(SubmissionReasons.ResultChannelUnavailable);
            if (_pending == _capacity) throw new InvalidOperationException(SubmissionReasons.ResultChannelFull);
            _pending++;
            return new Reservation(this);
        }
    }

    private void Publish(CommandResultDto result)
    {
        lock (_gate)
        {
            if (_closed) return;
            // Every publication owns a reservation, so a live queue always has room.
            _messages.Writer.TryWrite(result);
        }
    }

    public void ReleaseSent()
    {
        lock (_gate)
        {
            if (!_closed) _pending--;
        }
    }

    internal void Complete()
    {
        lock (_gate)
        {
            _completed = true;
            _messages.Writer.TryComplete();
        }
    }

    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _pending = 0;
            _messages.Writer.TryComplete();
            while (_messages.Reader.TryRead(out _)) { }
        }
    }

    internal void Abort() => _abort.TrySetResult();
    internal void Finish() => _finished.TrySetResult();

    private sealed class Reservation(ResultChannel channel) : ICommandResultReservation
    {
        private int _consumed;
        public void Publish(CommandResultDto result)
        {
            if (Interlocked.Exchange(ref _consumed, 1) == 0) channel.Publish(result);
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _consumed, 1) == 0) channel.ReleaseSent();
        }
    }
}

using System.Security.Cryptography;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class ResultChannelRegistry : ICommandResultChannels
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ResultChannel> _channels = new(StringComparer.Ordinal);
    private readonly HashSet<ResultChannel> _sessions = [];
    private readonly int _maxConnections;
    private readonly int _capacity;
    private bool _stopping;

    public ResultChannelRegistry(int maxConnections = 64, int capacity = 128)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConnections);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _maxConnections = maxConnections;
        _capacity = capacity;
    }

    public ResultChannel Open()
    {
        lock (_gate)
        {
            Guard.Reject(_stopping, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
            Guard.Reject(_sessions.Count == _maxConnections, () => new InvalidOperationException(SubmissionReasons.ResultChannelFull));
            var channel = new ResultChannel(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), _capacity);
            _channels.Add(channel.Id, channel);
            _sessions.Add(channel);
            return channel;
        }
    }

    public ICommandResultReservation Reserve(string channelId)
    {
        lock (_gate)
        {
            Guard.Reject(_stopping, () => new InvalidOperationException(SubmissionReasons.ServerStopped));
            var channel = _channels.GetValueOrDefault(channelId);
            Guard.Require(channel is not null, () => new InvalidOperationException(SubmissionReasons.ResultChannelUnavailable));
            return channel!.Reserve();
        }
    }

    public void Close(ResultChannel channel)
    {
        lock (_gate)
        {
            channel.Close();
            _channels.Remove(channel.Id);
        }
    }

    public void Finish(ResultChannel channel)
    {
        Close(channel);
        lock (_gate)
        {
            channel.Finish();
            _sessions.Remove(channel);
        }
    }

    public void StopAccepting()
    {
        lock (_gate) _stopping = true;
    }

    // Terminal runtime failure: no execution result is promised for abandoned work.
    public void AbortAll()
    {
        lock (_gate)
        {
            _stopping = true;
            _channels.Clear();
            foreach (var channel in _sessions)
            {
                channel.Close();
                channel.Abort();
            }
        }
    }

    public async Task AbortAsync(TimeSpan timeout)
    {
        AbortAll();
        Task finished;
        lock (_gate) finished = Task.WhenAll(_sessions.Select(channel => channel.Finished));
        await finished.WaitAsync(timeout);
    }

    // Called only after runtime drain, when all accepted commands have published.
    public async Task DrainAsync(TimeSpan timeout)
    {
        ResultChannel[] channels;
        lock (_gate)
        {
            _stopping = true;
            channels = _sessions.ToArray();
            foreach (var channel in channels) channel.Complete();
        }
        var finished = Task.WhenAll(channels.Select(channel => channel.Finished));
        try { await finished.WaitAsync(timeout); }
        catch (TimeoutException)
        {
            foreach (var channel in channels) channel.Abort();
            await finished;
        }
    }
}

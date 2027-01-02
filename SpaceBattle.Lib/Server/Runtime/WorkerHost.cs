using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace SpaceBattle.Lib.Server;

[JsonConverter(typeof(JsonStringEnumConverter<LifecyclePhase>))]
public enum LifecyclePhase { Created, Running, Stopping, Stopped, Faulted }

public sealed partial class GameServerRuntime
{
    private sealed partial class WorkerHost : ISupervisedWorker
    {
        private readonly BlockingCollection<ICommand> _inbox;
        private readonly GameThread _thread;
        private readonly GameExecutorPool _executors;
        private readonly Action<WorkerHost, Exception> _onFailure;
        private int _pending;

        // The runtime serializes transitions. The dispatcher reads the state without holding its lock.
        private volatile State _state = new Created();
        public LifecyclePhase Phase => _state.Phase;
        public Exception? Failure => _state.Failure;
        public string Id { get; }
        public int Capacity { get; }
        public int ExecutorCount { get; }
        public int BusyExecutors => _executors.Busy;
        public GameWorker Dispatcher { get; }
        public int Pending => Volatile.Read(ref _pending);

        public WorkerHost(string id, int capacity, IReadOnlyDictionary<string, ScheduledGame> games,
            object initialScope, Func<ICommand, Exception, ICommand> exceptionHandler, int executorCount,
            Action<WorkerHost, Exception> onFailure, GameServerRuntime runtime, int generation)
        {
            Id = id;
            _runtime = runtime;
            Generation = generation;
            Capacity = capacity;
            ExecutorCount = executorCount;
            _onFailure = onFailure;
            // Reserve controls independently of the changing number of games.
            _inbox = new BlockingCollection<ICommand>((int)Math.Min(int.MaxValue, (long)capacity + runtime._controlCapacity));
            _executors = new GameExecutorPool(executorCount);
            Dispatcher = new GameWorker(_inbox, games, exceptionHandler, executors: _executors);
            _thread = new GameThread(_inbox, exceptionHandler, initialScope)
            {
                OnFailure = error =>
                {
                    _onFailure(this, error);
                    // The coordinator cannot join the pool while holding the admission lock.
                    _executors.StopAndJoin();
                    _state = new Faulted(Failure ?? error, joined: true);
                }
            };
            _thread.SetStrategy(Iterate);
        }

        public void Charge(int delta) => Volatile.Write(ref _pending, _pending + delta);
        public void Start() => _state.Start(this);
        public void RequestStop() => _state.RequestStop(this);
        public void MarkJoined()
        {
            Guard.When(Pending != 0 && Failure is null,
                () => MarkFaulted(new InvalidOperationException($"{Id} stopped with {Pending} unfinished commands.")));
            _state = _state.Joined();
        }
        public void MarkFaulted(Exception error) => _state = new Faulted(Failure ?? error);

        public void Abort()
        {
            RequestStop();
            _thread.StopImmediately();
        }

        private void Iterate()
        {
            Dispatcher.RunIteration();
            _state.AfterIteration(this);
        }

        // Never join under the runtime lock. A final command or failure callback can still need it.
        public void JoinAndDispose() =>
            Guard.When(!_disposed, () =>
            {
                _disposed = true;
                _thread.JoinIfStarted();
                _executors.Dispose();
                while (Dispatcher.TryTakeCompletion(out var completion))
                    Guard.When(completion.Error is not null && Failure is null, () => _onFailure(this, completion.Error!));
                _inbox.Dispose();
            });

        private abstract class State(LifecyclePhase phase)
        {
            public LifecyclePhase Phase => phase;
            public virtual Exception? Failure => null;
            public virtual void Start(WorkerHost host) =>
                throw new InvalidOperationException($"Cannot start a {Phase} worker.");
            public virtual void RequestStop(WorkerHost host) { }
            public virtual void AfterIteration(WorkerHost host) { }
            public virtual State Joined() => new Stopped();
        }

        private sealed class Created() : State(LifecyclePhase.Created)
        {
            public override void Start(WorkerHost host)
            {
                try
                {
                    host._executors.Start();
                    host._thread.Start();
                    host._state = new Running();
                }
                catch (Exception error)
                {
                    host.MarkFaulted(error);
                    throw;
                }
            }

            public override void RequestStop(WorkerHost host) => host._state = new Stopping();
        }

        private sealed class Running() : State(LifecyclePhase.Running)
        {
            public override void RequestStop(WorkerHost host) => host._state = new Stopping();
        }

        private sealed class Stopping() : State(LifecyclePhase.Stopping)
        {
            public override void AfterIteration(WorkerHost host) =>
                Guard.When(host.Pending == 0, () => host._thread.StopImmediately());
        }

        private sealed class Stopped() : State(LifecyclePhase.Stopped);

        private sealed class Faulted(Exception error, bool joined = false) : State(LifecyclePhase.Faulted)
        {
            public bool JoinedPool => joined;
            public override Exception Failure => error;
            public override State Joined() => this;
        }
    }
}

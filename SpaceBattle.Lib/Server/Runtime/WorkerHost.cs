using System.Collections.Concurrent;

namespace SpaceBattle.Lib.Server;

public sealed partial class GameServerRuntime
{
    private sealed class WorkerHost : ISupervisedWorker
    {
        private readonly object _gate = new();
        private readonly BlockingCollection<ICommand> _inbox;
        private readonly GameWorker _worker;
        private readonly GameExecutorPool _pool;
        private readonly int _executorCount;
        private readonly HashSet<string> _running = new(StringComparer.Ordinal);
        private readonly GameThread _thread;
        private readonly int _capacity;
        private readonly TimeSpan _quantum;
        private readonly GameSession[] _games;
        private readonly Dictionary<string, GameSession> _sessions;
        private readonly object _initialScope;
        private readonly IGameScopeFactory _scopes;
        private readonly Func<ICommand, Exception, ICommand> _handler;
        private readonly SortedDictionary<long, GameCommandMessage> _pending = new();
        private long _sequence;
        private volatile State _state = new Created();

        private abstract class State
        {
            public virtual bool Alive => false;
            public virtual bool CanQueue => false;
            public virtual Exception? Failure => null;
            public virtual void Start(WorkerHost host) => throw new InvalidOperationException("Worker cannot restart.");
            public virtual void Join(GameThread thread) { }
        }

        private sealed class Created : State
        {
            public override bool CanQueue => true; // Preload restored messages before publishing the route.
            public override void Start(WorkerHost host)
            {
                host._pool.Start();
                host._state = new Running();
                try { host._thread.Start(); }
                catch
                {
                    host._state = new Created();
                    host._pool.StopAndJoin();
                    throw;
                }
            }
        }

        private sealed class Running : State
        {
            public override bool Alive => true;
            public override bool CanQueue => true;
            public override void Join(GameThread thread) => thread.Join();
        }

        private sealed class Faulted(Exception error, bool joining) : State
        {
            public override bool Alive => joining;
            public override Exception Failure => error;
            public override void Join(GameThread thread) => thread.Join();
        }

        private sealed class Stopping(State previous) : State
        {
            public override bool Alive => previous.Alive;
            public override Exception? Failure => previous.Failure;
        }

        private sealed class Stopped(Exception? failure) : State
        {
            public override Exception? Failure => failure;
        }

        public WorkerHost(string id, int capacity, TimeSpan quantum, GameSession[] games, object initialScope,
            IGameScopeFactory scopes, Func<ICommand, Exception, ICommand> handler, int executorCount, int generation = 0)
        {
            WorkerId = id; _capacity = capacity; _quantum = quantum; _games = games;
            _initialScope = initialScope; _scopes = scopes; _handler = handler; Generation = generation;
            _inbox = new BlockingCollection<ICommand>(capacity);
            _sessions = games.ToDictionary(g => g.Id);
            _executorCount = executorCount;
            _pool = new GameExecutorPool(executorCount);
            var scheduled = games.ToDictionary(game => game.Id, game => new ScheduledGame(quantum, TimeProvider.System,
                command => new Lease(this, game, command), (_, error) => throw new InvalidOperationException("Command reaction failed.", error)));
            _worker = new GameWorker(_inbox, scheduled, handler, executors: _pool);
            _thread = new GameThread(_inbox, handler, initialScope, error =>
            {
                lock (_gate)
                {
                    _state = new Faulted(FatalError ?? error, joining: true);
                }
                // Join here, outside both admission locks. Other workers remain available.
                _pool.StopAndJoin();
                lock (_gate) _state = new Faulted(FatalError ?? error, joining: false);
            });
            _thread.SetStrategy(_worker.RunIteration);
        }

        public string WorkerId { get; }
        public int Generation { get; }
        public bool IsAlive => _state.Alive;
        public bool IsFaulted => FatalError is not null;
        public Exception? FatalError => _state.Failure;
        public IReadOnlyList<string> AssignedGames => _games.Select(game => game.Id).ToArray();
        // Begun commands are never replayed: their finally block releases the reservation.
        public bool Owns(string id) => _sessions.ContainsKey(id);
        public bool IsDrained { get { lock (_gate) return _pending.Count == 0 && _running.Count == 0; } }

        public WorkerView Observe(bool accepting)
        {
            lock (_gate)
            {
                var open = accepting && _state.CanQueue && _pending.Count < _capacity;
                var counts = _pending.Values.ToLookup(m => m.GameId);
                var games = _games.Select(g => new GameView(g.Id, WorkerId, counts[g.Id].Count(),
                    _running.Contains(g.Id), open)).ToArray();
                return new WorkerView(WorkerId, Generation, IsFaulted, _pending.Count, _capacity,
                    _executorCount, _running.Count, games);
            }
        }

        public WorkerHost CreateReplacement(GameSession[] assigned) => new(WorkerId, _capacity, _quantum, assigned, _initialScope, _scopes, _handler, _executorCount, Generation + 1);

        public void Start()
        {
            lock (_gate) _state.Start(this);
        }

        public bool TryEnqueue(GameCommandMessage message)
        {
            lock (_gate)
            {
                if (!_state.CanQueue || _pending.Count >= _capacity) return false;
                long id = ++_sequence;
                _pending.Add(id, message);
                bool accepted = false;
                try
                {
                    accepted = _worker.TryEnqueue(message with { Command = new PendingCommand(this, id, message.Command, _sessions[message.GameId]) });
                    return accepted;
                }
                finally { if (!accepted) _pending.Remove(id); }
            }
        }

        public void StopAndRevokeOwnership()
        {
            State previous;
            lock (_gate)
            {
                previous = _state;
                if (previous is Stopped) return;
                _state = new Stopping(previous);
            }
            _thread.StopImmediately();
            previous.Join(_thread);
            _pool.Dispose();
            _inbox.Dispose();
            lock (_gate) _state = new Stopped(FatalError);
        }

        public IReadOnlyList<GameCommandMessage> DrainPendingCommands()
        {
            lock (_gate)
            {
                var pending = _pending.Values.ToArray();
                _pending.Clear();
                return pending;
            }
        }

        private sealed class Lease(WorkerHost host, GameSession game, ICommand quantum) : ICommand
        {
            public void Execute()
            {
                lock (host._gate) host._running.Add(game.Id);
                try { host._scopes.Execute(game.Scope, quantum); }
                catch (Exception error)
                {
                    lock (host._gate)
                    {
                        host._state = new Faulted(host.FatalError ?? error, joining: true);
                    }
                    throw;
                }
                finally { lock (host._gate) host._running.Remove(game.Id); }
            }
        }

        private sealed class PendingCommand(WorkerHost host, long id, ICommand inner, GameSession game) : ICommand
        {
            public void Execute()
            {
                // Keep unstarted messages in the ledger for the next pool.
                lock (host._gate)
                    if (!host._state.CanQueue) return;
                try { CommandExecution.Execute(inner, host._handler); }
                finally
                {
                    try { game.Publish?.Invoke(game.Id); }
                    finally { lock (host._gate) host._pending.Remove(id); }
                }
            }
        }
    }
}

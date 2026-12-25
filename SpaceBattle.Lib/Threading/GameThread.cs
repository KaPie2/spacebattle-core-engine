using System;
using System.Threading;
using System.Collections.Concurrent;
using App;

namespace SpaceBattle.Lib
{
    public class GameThread : ICommandReceiver
    {
        private readonly Thread _thread;
        private readonly BlockingCollection<ICommand> _queue;
        private readonly Func<ICommand, Exception, ICommand> _exceptionHandler;
        private readonly object? _initialScope;
        private volatile bool _stopRequested = false;
        private Action _strategy;
        private readonly Action<Exception>? _onFatalError;

        public BlockingCollection<ICommand> Queue => _queue;

        public GameThread(
            BlockingCollection<ICommand> queue,
            Func<ICommand, Exception, ICommand> exceptionHandler,
            object? initialScope = null,
            Action<Exception>? onFatalError = null)
        {
            _queue = queue ?? throw new ArgumentNullException(nameof(queue));
            _exceptionHandler = exceptionHandler ?? throw new ArgumentNullException(nameof(exceptionHandler));
            _initialScope = initialScope;
            _onFatalError = onFatalError;
            _strategy = DefaultExecutionLoop;
            _thread = new Thread(Run);
        }

        // прием команды в очередь потока через интерфейс icommandreceiver
        public void Receive(ICommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            _queue.Add(command);
        }

        // запуск выполнения потока
        public void Start() => _thread.Start();

        // немедленная остановка цикла
        public void StopImmediately()
        {
            _stopRequested = true;
        }

        // подмена текущей стратегии выполнения
        public void SetStrategy(Action newStrategy)
        {
            _strategy = newStrategy ?? throw new ArgumentNullException(nameof(newStrategy));
        }

        // основной цикл обработки команд
        private void Run()
        {
            try { RunCore(); }
            catch (Exception error) when (_onFatalError is not null) { _onFatalError(error); }
        }

        private void RunCore()
        {
            if (_initialScope != null)
            {
                // установка начальной области видимости для потока
                Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", _initialScope).Execute();
            }

            while (!_stopRequested)
            {
                _strategy();
            }
        }

        // стандартная стратегия извлечения и выполнения команды из очереди
        private void DefaultExecutionLoop()
        {
            if (_queue.TryTake(out var cmd, 50))
            {
                try
                {
                    cmd.Execute();
                }
                catch (Exception ex)
                {
                    _exceptionHandler(cmd, ex).Execute();
                }
            }
        }

        // ожидание завершения потока
        public void Join() => _thread.Join();
    }
}

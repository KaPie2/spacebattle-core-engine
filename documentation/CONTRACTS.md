# Действующие контракты

Снимок `b802466`, 10.12.2026. Это описание существующего API, не утверждение полноты требований. Перед изменением проверь реальные файлы по [карте](PROJECT_MAP.md). Реализация HTTP-контрактов в PR №55 описана отдельно ниже; она ещё не входит в эту ветку. Оставшиеся вопросы — в [спецификации](PROJECT_SPEC.md).

## Типы и несовпадения с учебными примерами

| Контракт | Реальная сигнатура / замечание |
| --- | --- |
| SpaceBattle.Lib.ICommand | `void Execute()` |
| App.ICommand | Отдельный тип из DLL для IoC.Register/Current.Set/Clear; одинаковое имя метода не делает интерфейсы взаимозаменяемыми |
| IMovingObject | `NVector Position { get; set; }`, `NVector Velocity { get; }`; не Location |
| IRotatingObject | `Angle Angle { get; set; }`, `Angle AngleVelocity { get; set; }`; не CurrentAngle/AngularVelocity |
| NVector | `params int[] coords`, Size, readonly indexer, +, Equals/hash, ==/!= |
| Angle | `int[] degrees`, Degrees/Denominator, +, Equals/==/!=; GetHashCode пока бросает NotImplementedException; Sin/Cos отсутствуют |
| ICommandReceiver | `void Receive(ICommand command)`; не обещает единый неблокирующий результат для всех реализаций |
| IWorkerInbox | `bool TryEnqueue(GameCommandMessage message)`; конкурентный приём, false при полном inbox |
| GameCommandMessage | `(string GameId, ICommand Command)` — внутрипроцессное сообщение, не сериализуемый wire envelope |
| IScheduledGame | `ICommand` + `bool HasWork`; ScheduledGame сейчас готова только при непустой очереди |
| IGameScopeFactory | `object Create()`, `void Execute(object gameScope, ICommand command)` |
| IGameCommandFactory | `ICommand Create(CommandRequestDto request)`; конкретная фабрика для сервера отсутствует |
| IGameReceiverRegistry | `bool TryGet(string gameId, out ICommandReceiver receiver)`; конкретного реестра для хоста нет |
| IAdapterFactory<T> | `T Create(IDictionary<string, object> obj)`; IoC-ключ адаптера возвращает **T**, а не саму фабрику |

## IoC: producer → consumer

Сначала `new App.Scopes.InitCommand().Execute()`, затем создать/установить дочерний scope. Регистрация возвращает системную команду и применяется только после `.Execute()`.

| Ключ | Аргументы → результат | Кто предоставляет / использует |
| --- | --- | --- |
| IoC.Register | string, Func<object[],object> → App.ICommand | DLL; все Register* |
| IoC.Scope.Create | необязательный parent → object scope | DLL; GameScopeFactory/tests |
| IoC.Scope.Current | без аргументов → object | DLL; границы исполнения |
| IoC.Scope.Current.Set | object scope → App.ICommand | DLL; GameScopeFactory/GameThread/tests |
| IoC.Scope.Current.Clear | без аргументов → App.ICommand | DLL; teardown теста |
| Commands.MoveCommand | property bag → ICommand | RegisterIoCDependencyMoveCommand; клиент доменных команд |
| Commands.RotateCommand | property bag → ICommand | RegisterIoCDependencyRotateCommand |
| Commands.Macro | один аргумент ICommand[] → ICommand | RegisterIoCDependencyMacroCommand |
| Macro.Move / Macro.Rotate | аргументы целевых команд → ICommand | RegisterIoCDependencyMacroMoveRotate → CreateMacroCommandStrategy |
| Specs.Move / Specs.Rotate | без аргументов → string[] ключей команд | Конфигурация игры; CreateMacroCommandStrategy |
| Commands.CommandInjectable | без аргументов → CommandInjectableCommand | RegisterDependencyCommandInjectableCommand |
| Actions.Start | словарь: operation:string, obj:object → ICommand отправки | RegisterIoCDependencyActionsStart; разрешает Commands.{operation} и Game.CommandReceiver |
| Actions.Stop | словарь: obj:ICommandInjectable → StopCommand | RegisterIoCDependencyActionsStop |
| Game.CommandReceiver | без аргументов → ICommandReceiver | Сборка игры; Actions.Start |
| Commands.Send | ICommand, ICommandReceiver → SendCommand | RegisterIoCDependencySendCommand; Actions.Start/retry |
| Commands.Repeated | ICommand → RepeatedCommand | RegisterIoCDependencyExceptionHandler; RepeatOnceCommand |
| Exception.Handler | **экземпляры** ICommand, Exception → ICommand-реакция | RegisterIoCDependencyExceptionHandler; worker/game error policy |
| Exception.Handler.Register | Type команды, Type исключения, Func<ICommand,Exception,ICommand> → RegisterExceptionRouteCommand | Регистрация маршрутов конкретного scope; команда реализует оба ICommand |
| Logger.Log | без аргументов → Action<string> | Должна дать сборка scope; LogExceptionCommand |
| Adapters.IMovingObject / Adapters.IRotatingObject | property bag → соответствующий адаптер | RegisterAdapterCommand<T>; регистрации команд |
| Adapters.{T.Name} | property bag → T | Сгенерированная регистрация; AutoInjectedCommandFactory |
| Adapters.Source.{T.Name} | без аргументов → string исходника | Сгенерированная регистрация |
| Adapters.Template | без аргументов → string шаблона, необязательный override | Конфигурация; AdapterCodeGenerator |
| {Interface.Name}.{Property}.Get | property bag → значение свойства | Регистрации свойств в scope; getter адаптера |
| {Interface.Name}.{Property}.Set | property bag, значение → **App.ICommand** | Регистрации свойств; setter адаптера |
| {TargetInterface.Name}.{PropertyName}.{MethodName} | args → значение | AdapterAttribute + регистрация static strategy; custom getter |
| Collision.Checker | необязательное расстояние → ICollisionChecker | RegisterIoCDependencyCollision |
| Collision.Grid | необязательный cellSize → ISpatialGrid | RegisterIoCDependencyCollision |
| Commands.CheckCollision | IMovingObject, ISpatialGrid, ICollisionChecker → ICommand | RegisterIoCDependencyCollision |
| Commands.CollisionHandler | два IMovingObject → ICommand | Требуется регистрация игры; общей реализации пока нет |

Для текущего `Actions.Start` значение operation для Move — `MoveCommand`, а не `Move`: оно дописывается к `Commands.`. `Commands.Move` встречается в тестах автоинъекции как явно выбранное имя, это не автоматический alias. Имена из учебных примеров с двоеточиями/FullName нельзя механически переносить.

Граница `params`: если нужен один аргумент-массив для Commands.Macro, не разверни его случайно в несколько аргументов. Повторный RegisterAdapterCommand<T>.Execute заново строит/компилирует регистрацию; обычный Resolve переиспользует замкнутую фабрику. Общего кэша компиляции по типу между scopes сейчас нет.

## Приём и DTO

В [CommandSubmission.cs](../SpaceBattle.Lib/Server/Submission/CommandSubmission.cs):

```csharp
CommandRequestDto(string GameId, string Command, JsonElement Arguments,
                  long Generation, string? CommandId = null)
CommandAcceptedResponseDto(bool Accepted, string? Reason = null,
                           string? CommandId = null)
GameSnapshotDto(string GameId, long Generation, JsonElement State)
ServerSnapshotDto(int FormatVersion, long Generation,
                  IReadOnlyList<GameSnapshotDto> Games,
                  IReadOnlyDictionary<string, string> Routes)
```

`Submit` вызывает validator → registry.TryGet → factory.Create → receiver.Receive. Обрабатывает InvalidOperationException от создания/приёма как отказ с Reason. Это ещё не полный набор сетевых ошибок. Validator проверяет непустые GameId/Command, Generation >= 0 и не null/undefined Arguments; он не проверяет актуальность поколения или аргументы конкретной команды.

`GameCommandRouter.Route` отдельно возвращает `Accepted`, `GameNotFound`, `QueueFull`. Нужен контракт перехода к Submission без потери отказа. `GameThread.Receive` вызывает блокирующий Add; `ScheduledGame.Receive` — обычный Queue.Enqueue. Не считать все реализации ICommandReceiver потокобезопасными/неблокирующими.

Сериализатор использует System.Text.Json с JsonSerializerDefaults.Web и делает DTO round-trip. FormatVersion хранится, но поддерживаемые версии не валидируются; pending commands в модели нет. Это заготовка для АР-10.

## Порядок ошибок и scope

Router сначала перебирает типы команды (конкретный класс → базовые классы → интерфейсы → object), внутри — иерархию исключения. Поэтому специфичность команды является внешним приоритетом. Для конкурирующих интерфейсных маршрутов не обещать дополнительный порядок без теста/контракта. Fallback — LogExceptionCommand, который требует Logger.Log.

`GameScopeFactory.Execute` устанавливает target scope через App.ICommand и восстанавливает previous в finally; reflection не используется. Ошибку внутренней игровой команды следует обрабатывать **внутри** этой границы. В `ScheduledGame` CommandExecution выбирает/исполняет реакцию внутри кванта; ошибка самой реакции может выйти наружу. `InSeparateScopeCommand` не входит в текущий контракт; использовать явное переключение и восстановление скоупа через GameScopeFactory.


## HTTP-контракт в PR №55 (другая ветка)

Версия `feature/server-endpoints`, SHA `f945af1`; этот раздел описывает стык для будущего объединения, а не наличие реализации в текущем checkout.

- `POST /commands` использует `CommandRequestDto` и возвращает `CommandAcceptedResponseDto` из №54.
- HTTP 202 — принято; 400 — некорректный запрос/команда/аргументы; 404 — неизвестная игра; 409 — несовпадение generation; 429 — лимит незавершённых команд воркера; 503 — приём остановлен.
- `generation` сравнивается с конфигурацией игры, автоматической смены поколения нет. `commandId` необязателен, возвращается в ответе и логе; дедупликация не реализована.
- `GameServerRuntime` соединяет registry и router. Лимит покрывает всё принятое незавершённое исполнение воркера; квота освобождается после команды и обработки ошибки.
- Фабрика проверяет аргументы при приёме. Игровые объекты и адаптеры разрешаются при Execute на воркере в игровом скоупе.
- Остановка закрывает приём, дожидается принятых команд и Join потоков. Она кооперативная и требует завершающихся команд/обработчиков.
- Отдельный сетевой результат и WebSocket пока не реализованы. Их формат и доставка определяются на следующем этапе.

Код и инструкция: [PR №55](https://github.com/KaPie2/spacebattle-core-engine/pull/55). При объединении обновить этот раздел по итоговому коду.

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
                  long Generation, string? CommandId = null,
                  string? ResultChannelId = null)
CommandAcceptedResponseDto(bool Accepted, string? Reason = null,
                           string? CommandId = null)
GameSnapshotDto(string GameId, long Generation, JsonElement State)
ServerSnapshotDto(int FormatVersion, long Generation,
                  IReadOnlyList<GameSnapshotDto> Games,
                  IReadOnlyDictionary<string, string> Routes)
```

`Submit` вызывает validator → registry.TryGet → factory.Create → при указанном ResultChannelId резервирует результат и оборачивает команду → receiver.Receive. При отказе резерв освобождается. Обрабатывает InvalidOperationException от создания/приёма как отказ с Reason. Validator проверяет непустые GameId/Command, Generation >= 0 и не null/undefined Arguments; при ResultChannelId требует непустой CommandId длиной до 128 символов. Актуальность поколения проверяет ConfiguredRequestValidator, аргументы команды — зарегистрированная фабрика.

`GameCommandRouter.Route` отдельно возвращает `Accepted`, `GameNotFound`, `QueueFull`. GameServerRuntime переводит отказы router в причины отказа Submission. `GameThread.Receive` вызывает блокирующий Add; `ScheduledGame.Receive` — обычный Queue.Enqueue. Не считать все реализации ICommandReceiver потокобезопасными/неблокирующими.

Сериализатор использует System.Text.Json с JsonSerializerDefaults.Web и делает DTO round-trip. FormatVersion хранится, но поддерживаемые версии не валидируются; pending commands в модели нет. Это заготовка для АР-10.

## Порядок ошибок и scope

Router сначала перебирает типы команды (конкретный класс → базовые классы → интерфейсы → object), внутри — иерархию исключения. Поэтому специфичность команды является внешним приоритетом. Для конкурирующих интерфейсных маршрутов не обещать дополнительный порядок без теста/контракта. Fallback — LogExceptionCommand, который требует Logger.Log.

`GameScopeFactory.Execute` устанавливает target scope через App.ICommand и восстанавливает previous в finally; reflection не используется. Ошибку внутренней игровой команды следует обрабатывать **внутри** этой границы. В `ScheduledGame` CommandExecution выбирает/исполняет реакцию внутри кванта; ошибка самой реакции может выйти наружу. `InSeparateScopeCommand` не входит в текущий контракт; использовать явное переключение и восстановление скоупа через GameScopeFactory.


## HTTP-контракт интегрированного сервера

Версия `feature/server-endpoints`, SHA `f945af1`; реализация интегрирована в рабочее дерево feature_ioc 11.12.2026.

- `POST /commands` использует `CommandRequestDto` и возвращает `CommandAcceptedResponseDto` из №54.
- HTTP 202 — принято; 400 — некорректный запрос/команда/аргументы; 404 — неизвестная игра; 409 — несовпадение generation или недоступный канал; 429 — лимит незавершённых команд воркера или результатов канала; 503 — приём остановлен.
- `generation` сравнивается с конфигурацией игры, автоматической смены поколения нет. `commandId` необязателен только без `resultChannelId`; возвращается в ответе, логе и результате; дедупликация не реализована.
- `GameServerRuntime` соединяет registry и router. Лимит покрывает всё принятое незавершённое исполнение воркера; квота освобождается после команды и обработки ошибки.
- Фабрика проверяет аргументы при приёме. Игровые объекты и адаптеры разрешаются при Execute на воркере в игровом скоупе.
- Остановка закрывает приём, дожидается принятых команд и Join потоков. Она кооперативная и требует завершающихся команд/обработчиков.
- WebSocket и сетевой результат добавлены поверх базы `43b553e`; контракт описан ниже. Выполнение новых тестов пока не подтверждено.

Код и инструкция: [PR №55](https://github.com/KaPie2/spacebattle-core-engine/pull/55). Инструкция запуска — в README.

## WebSocket results v1

Выбор и wire-примеры — ADR-015 в [DECISIONS](../DECISIONS.md). `GET /ws/results`, обязательный subprotocol `spacebattle.results.v1`. Сначала сервер отправляет `ready` с `version:1` и случайным `resultChannelId`. Клиент передаёт канал в POST /commands; игровые команды через WS не принимаются (закрытие 1008). Неизвестный/закрытый канал даёт HTTP 409, reason `Result channel unavailable.`; полный канал — 429, `Result channel full.`. При отсутствии канала сохраняется прежний HTTP-режим. Неверный upgrade/subprotocol — 400; превышение числа соединений — 429; остановка — 503.

В [CommandResults.cs](../SpaceBattle.Lib/Server/Submission/CommandResults.cs):

```csharp
CommandResultErrorDto(string Code, string Message)
CommandResultDto(string GameId, long Generation, string CommandId,
                 string Status, CommandResultErrorDto? Error = null)
// Также сериализуются Type = "commandResult", Version = 1.
ICommandResultChannels.Reserve(string channelId) // → ICommandResultReservation
ICommandResultReservation.Publish(CommandResultDto result) // void, неблокирующий, не бросает
ICommandResultReservation.Dispose() // освобождает неопубликованный резерв
```

JSON использует camelCase. Status: `succeeded` или `failed`; error.code: `execution_failed` либо `error_handler_failed`. Нет состояния игры, CLR-типов, stack trace. Результат исходного Execute не подменяется успехом реакции. Обработка выполняется в scope игры; исключение реакции не маршрутизируется повторно. В композиции используется завершающее логирование; асинхронный retry не входит в семантику v1.

`ResultChannelRegistry` ограничивает число сессий; `ResultChannel` — всё зарезервированное, буферизованное и отправляемое по каналу. `ResultWebSocketSession` имеет одного sender и одного receiver; отправка и close ограничены тайм-аутом. Настройки: `MaxResultConnections=64`, `ResultCapacity=128`, `ResultSendTimeoutMilliseconds=5000`, все строго положительны.

Разрыв не отменяет принятую работу; результаты старого канала не переносятся на новый. Нет replay, дедупликации или подтверждения получения клиентом. Между HTTP-ответом и WS-результатом нет порядка; между играми нет общего FIFO. При shutdown закрывается приём, runtime завершает принятое, затем каналы дренируются в пределах тайм-аута и закрываются с 1001 либо прерываются. Зависший Execute принудительно не прерывается.

## Worker / executor (ADR-020)

GameServerRuntime принимает необязательные аргументы executorsPerWorker=1 и lateCommandCapacity=32. В appsettings заданы два исполнителя на воркер. Всего запускается WorkerCount диспетчеров и WorkerCount * ExecutorsPerWorker исполнителей.

GameScheduler.TryLease переводит Ready в Running; Complete вызывается диспетчером после GameExecutorPool.Completion. Поступления во время Running остаются в GameSlot и после возврата добавляются в хвост очереди. Непустая игра возвращается в Ready, пустая в Empty. Сетевой контракт и ICommand.Execute не меняются. Полная квота WorkerHost включает inbox, ожидающие и выполняемые команды; занятость всех executor-ов сама по себе не отказ, исчерпание backlog возвращает прежний 429.

GameServerRuntime.Phase и поле `phase` каждого воркера в GET /internal/workers принимают значения Created, Running, Stopping, Stopped и Faulted. RunningWorkerCount считает только Running. Повторный Start в Running безопасен. После начала остановки или фатального сбоя Start отклоняется. Все вызовы StopAsync разделяют одну задачу. Пока завершается штатный перенос, сервер уже закрывает приём, а диспетчеры ещё могут работать в Running.

Фатальный сбой закрывает приём и прерывает незавершённые переносы. Диспетчер источника прерванного переноса получает немедленный запрос остановки. Неисполненный остаток остаётся в Pending и приводит к Faulted. Остальные исправные воркеры завершают принятую работу. После присоединения потоков StopAsync сообщает AggregateException. При Faulted у игры ещё может быть выданный квант. Зависший Execute не прерывается. Автоматическая замена воркера остаётся отдельной задачей.

## Ручной перенос внутри процесса (ADR-021)

`IWorkerTransfers.TransferAsync(gameId, targetWorkerId)` завершает задачу после подключения либо отказа. Имена воркеров начинаются с `worker-1`. Идентификаторы игр уникальны на сервере. Прежний ICommandReceiver остаётся действительным. `Workers()` возвращает копию назначений и счётчиков без доступа к объектам кораблей. Pending включает выполняемые и ожидающие команды. BusyExecutors — мгновенная загрузка потоков, значение может измениться сразу после чтения.

При заданном `WorkerControl:Key` (минимум 32 символа) оба маршрута требуют `X-Worker-Key`. Без настройки они не регистрируются. Неверный ключ даёт 401, некорректная настройка прерывает запуск. Ключ служит для оператора, не передаётся игровому клиенту.

- GET /internal/workers — массив workerId, pending, capacity, executors, busyExecutors, games. Для игры доступны gameId, pending, transferring. Пока transferring=true, указан прежний владелец, который сохраняет квоту.
- POST /internal/games/{gameId}/transfer-worker — тело `{"targetWorkerId":"worker-2"}`. Ответ содержит gameId, targetWorkerId и status. Обрыв запроса отменяет ожидание клиента, уже начатая операция продолжается.

| Результат | HTTP | Что делать |
| --- | --- | --- |
| Transferred / AlreadyAssigned | 200 | Игра назначена указанной цели |
| Отсутствует targetWorkerId | 400 | Исправить запрос |
| UnknownGame / UnknownWorker | 404 | Проверить идентификаторы |
| InProgress | 409 | Дождаться завершения текущего переноса |
| TargetFull | 429 | Игра снова подключена к источнику, можно повторить позже |
| Stopped | 503 | Сервер останавливается или произошёл фатальный сбой |

При переносе POST /commands сохраняет прежний контракт. Буфер прокси ограничен положительным GameServer:LateCommandCapacity (по умолчанию 32 на одну перемещаемую игру). Каждая ожидающая команда также входит в общую квоту источника. Если любой лимит исчерпан, клиент получает 429, счётчики не увеличиваются. Сохраняется порядок приёма внутри одной игры в одном процессе. Гарантий общего порядка разных игр и восстановления после потери процесса нет.

### Автоматическая балансировка

`GameAssignment.Running` показывает, выдан ли квант исполнителю. При ручном переносе возможны одновременно Running и Transferring, пока прежний исполнитель завершает квант. `WorkerMove(GameId, Source, Target)` содержит только идентификаторы. `GameServerRuntime.TryBalanceAsync(move)` возвращает true после успешного подключения на цели. При смене владельца, занятом исполнителе игры, недостатке места, параллельной передаче той же игры или остановке возвращает false.

Секция `GameServer:Balancing` включает фоновую службу при Enabled=true. IntervalMilliseconds, RequiredSamples и CooldownSeconds должны быть положительными. Значения и сценарий проверки приведены в [README](../README.md). За паузой после попытки следует новая серия замеров. Операторские HTTP-маршруты включаются отдельно.

Для передачи маршрутов между запусками GameSession.WorkerId задаёт известного владельца. Без него применяется распределение по порядку. StoppedRoutes() возвращает копию назначений после успешного запуска, завершения переносов и остановки. Во время работы актуальные назначения доступны через Workers().

Runtime всегда использует пул, GameWorker без пула сохраняет синхронную композицию. Остановка закрывает приём и ожидает все потоки. Фатальная ошибка кванта прекращает диспетчеризацию и приём; StopAsync после join бросает AggregateException, не объявляя остаток выполненным. В этой базе нет автоматической замены и переноса: они остаются в отдельных PR. Зависший Execute может не дать shutdown завершиться.

## Агрегат Ship, списание топлива и транзакции (PR №53)

- `Ship` реализует `IMovingObject`, `IRotatingObject` и `IFuelable`.
- `ShipSnapshot` (сериализуемый формат для снимков и UI): `shipId` (`string`), `position` (`int[]`), `velocity` (`int[]`), `direction` (`int[]` `[Degrees, Denominator]`), `angleVelocity` (`int[]?` `[Degrees, Denominator]`), `fuelLevel` (`int`), `fuelConsumption` (`int`).
- Необязательные поля `MovingObjectOptions`: `Direction`, `AngleVelocity`, `FuelLevel`, `FuelConsumption` (по умолчанию угол `[0, 360]`, топливо `0`, расход `0`).
- В игровом scope `ConfiguredGameFactory` регистрируются `Transaction.Manager`, `Commands.BurnFuel`, `Ship.Create`, `Ship.Move`, `Ship.Rotate`, `Ship.CreateSnapshot`, `Ship.FromSnapshot`, `Ship.ToJson`, `Ship.FromJson`, `Game.Object`, `Game.Ship`, а `Commands.MoveCommand` и `Commands.RotateCommand` делегируют к `Ship.Move` и `Ship.Rotate`.
- `MoveShipCommand` выполняет движение и однократное списание `FuelConsumption` внутри транзакции `ITransactionManager`: доменные события (`PositionChangedEvent`, `FuelBurnedEvent`) публикуются только после успешного `Commit()`, а при нехватке топлива или иной ошибке выполняется `Rollback()` без изменения состояния и без публикации событий.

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
| Angle | Два целых числа `[шаг, N]`, N > 0. `Degrees` — шаг по модулю N, градусы только при N = 360. Сравнение и хеш учитывают N. |
| Ship.TurnLeft, Ship.TurnRight | Аргумент `degrees` в градусах. При N = 8 поворот на 45° меняет курс на одно деление. Если число делений дробное, при исполнении возникает CommandException. Без аргумента применяется AngleVelocity. |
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
| Actions.Start | Изменяемый словарь с operation:string, obj:object и необязательным actionId:string → ICommand первой отправки. В словарь записывается descriptor:ICommandInjectable | RegisterIoCDependencyActionsStart, Commands.{operation}, Game.CommandReceiver, Commands.Send |
| Actions.Stop | Словарь с descriptor:ICommandInjectable, прежним obj:ICommandInjectable или actionId:string в порядке приоритета → ICommand | RegisterIoCDependencyActionsStop |
| Actions.StopById | Непустой строковый ID → StopCommand для текущего запуска или EmptyCommand при отсутствии активного ID | Внутренний ключ RegisterIoCDependencyActionsStart в scope игры |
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
| Collision.DiscreteChecker | CollisionMaskTable → ICollisionChecker | RegisterIoCDependencyCollision. Объекты реализуют IShapedObject, при отсутствии курса используется нулевой угол по умолчанию |
| Collision.Grid | необязательный cellSize → ISpatialGrid | RegisterIoCDependencyCollision |
| Commands.CheckCollision | IMovingObject, ISpatialGrid, ICollisionChecker, необязательный IMovingObject с траекторией → ICommand | RegisterIoCDependencyCollision. Обработчик получает исходный объект и кандидата |
| Commands.CollisionHandler | два IMovingObject → ICommand | Требуется регистрация игры; общей реализации пока нет |

Для текущего `Actions.Start` значение operation для Move — `MoveCommand`, а не `Move`: оно дописывается к `Commands.`. `Commands.Move` встречается в тестах автоинъекции как явно выбранное имя, это не автоматический alias. Имена из учебных примеров с двоеточиями/FullName нельзя механически переносить.

По ADR-031 обе регистрации Actions выполняются один раз на игру. Подготовка Start выдаёт дескриптор без отправки. Выполнение Start ставит первый шаг в очередь. Повтор той же выполненной команды запуска не создаёт второй цикл. Для нового запуска нужен новый Start. Непустой actionId уникален среди активных действий игры с учётом регистра. При занятом имени запуск отклоняется. После ошибки операции или отправки ошибка передаётся вызывающему коду, автоматическое продолжение прекращается.

Для остановки до первой отправки используют дескриптор. Stop по имени выбирает активное действие при разрешении зависимости. Повторная остановка через тот же дескриптор безопасна. После повторного использования имени новый запрос Stop по имени адресуется уже новому действию. Сетевой поток не вызывает ScheduledGame.Receive напрямую.

Граница `params`: если нужен один аргумент-массив для Commands.Macro, не разверни его случайно в несколько аргументов. `AdapterCodeGenerator.Generate` принимает только интерфейсы со свойствами (включая write-only, массивы, закрытые generic-свойства и наследуемые свойства) и отклоняет с `NotSupportedException` методы, индексаторы, события, `init`-сеттеры и открытые generic-интерфейсы (а неинтерфейсные типы — с `ArgumentException`, `null` — с `ArgumentNullException`). При одинаковых `(InterfaceType, AdapterSource, RegistrationSource)` `RegisterAdapterCommand<T>.Execute` переиспользует скомпилированную сборку и тип команды регистрации через ограниченный `AdapterRegistrationCache` (`DefaultMaxEntries = 256`), продолжая регистрировать фабрику, исходник и `[Adapter]`-стратегии в текущем IoC scope; изменение `Adapters.Template` или исходников компилирует отдельный вариант без утечки между scopes.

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

- Запускаемый сервер определяет роль для каждого запроса по `X-Game-Code`. `GET /monitor/role` возвращает `role` со значением `observer`, `player` или `admin`. Код без совпадения и отсутствие заголовка дают права наблюдателя.
- Игроку доступны `POST /commands` и `POST /games/{id}/program`. Остальные игровые POST требуют администратора. Отказ с HTTP 403 предшествует постановке в очередь и пересылке на другой сервер. Маршруты `/internal` сохраняют собственную проверку ключей.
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

GameServerRuntime.Phase и поле `phase` каждого воркера в GET /internal/workers принимают значения Created, Running, Stopping, Stopped и Faulted. RunningWorkerCount считает только Running. Повторный Start в Running безопасен. После начала остановки или перехода сервера в Faulted вызов Start отклоняется. Все вызовы StopAsync разделяют одну задачу. Пока завершается штатный перенос, сервер уже закрывает приём, а диспетчеры ещё могут работать в Running.

При фатальном сбое приём закрывается для игр пострадавшего воркера. До завершения всех его исполнителей игра остаётся за ним. Незавершённый перенос при сбое источника или цели возвращает Stopped. Замена исполняет неначатый остаток текущих игр. При отключении или исчерпании замен сервер закрывает приём и сообщает ошибку остановки.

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

Runtime использует пул. Нулевой maxWorkerReplacements отключает восстановление, тогда фатальный сбой закрывает приём на сервере. По умолчанию разрешены три замены каждого воркера. Зависший Execute удерживает владение до завершения.

## Агрегат Ship, списание топлива и транзакции (PR №53)

- `Ship` реализует `IMovingObject`, `IRotatingObject` и `IFuelable`.
- `ShipSnapshot` (сериализуемый формат для снимков и UI): `shipId` (`string`), `position` (`int[]`), `velocity` (`int[]`), `direction` (`int[]` `[Degrees, Denominator]`), `angleVelocity` (`int[]?` `[Degrees, Denominator]`), `fuelLevel` (`int`), `fuelConsumption` (`int`).
- Необязательные поля `MovingObjectOptions`: `Direction`, `AngleVelocity`, `FuelLevel`, `FuelConsumption` (по умолчанию угол `[0, 360]`, топливо `0`, расход `0`).
- В игровом scope `ConfiguredGameFactory` регистрируются `Transaction.Manager`, `Commands.BurnFuel`, `Ship.Create`, `Ship.Move`, `Ship.Rotate`, `Ship.CreateSnapshot`, `Ship.FromSnapshot`, `Ship.ToJson`, `Ship.FromJson`, `Game.Object`, `Game.Ship`, а `Commands.MoveCommand` и `Commands.RotateCommand` делегируют к `Ship.Move` и `Ship.Rotate`.
- `MoveShipCommand` отдельно заполняет пустой внешний словарь исходным состоянием корабля. При отказе заполнения словарь остаётся пустым. Для движения команда проверяет координаты и топливо, затем фиксирует поля словаря одной транзакцией. Только после успешного `Commit()` меняются позиция и топливо корабля и добавляются `PositionChangedEvent` и `FuelBurnedEvent`.
- `Rollback()` очищает отложенные изменения. При ошибке записи `TransactionManager.Commit()` сам восстанавливает прежние значения и удаляет добавленные ключи в обратном порядке, закрывает транзакцию и передаёт исходную ошибку. Требуются один владелец и словарь, допускающий восстановление. При отказе восстановления менеджер продолжает обработку остальных ключей и сообщает все ошибки через `AggregateException`. В этом случае словарь может остаться частично изменённым.

## Состояние и восстановление (ADR-023, 25.12.2026)

Договорённость ветки feature/server-resilience для совместной интеграции. GET доступны без операторского ключа на демонстрационном сервере. Настройте разные GameServer:ServerId для разных процессов.

| Маршрут | JSON |
| --- | --- |
| GET /workers | serverId, pending, capacity, busyExecutors, availableExecutors и workers[]. У воркера есть workerId, generation (число замен), faulted, pending, capacity, executors, busyExecutors, availableExecutors и games[] |
| GET /games | Массив записей serverId, gameId, generation, workerId, pending, running, accepting |
| GET /games/{id}/state | Поля записи игры и ships[]. Для неизвестной игры HTTP 404 |

pending включает выполняемое. running означает активный квант. accepting учитывает общую квоту воркера и возможность приёма в момент наблюдения. Итог приёма определяет POST /commands. HTTP 429 означает переполнение, 503 — остановку или недоступность владельца. Журнал использует GET /ws/results с подпротоколом spacebattle.results.v1, сопоставляет по commandId и не повторяет команды после разрыва.

Корабль содержит id, position и velocity (целочисленные массивы одинаковой ненулевой длины), direction и angularVelocity (целые значения в единицах angleDenominator), fuelLevel и fuelConsumption (целые неотрицательные). Необязательное поле `speed` в снимке хранит конечный неотрицательный модуль скорости до округления. Поле опускается, если длина `velocity` точно передаёт этот модуль. В старых снимках используется длина `velocity`. Свойства Game.Object — Position, Velocity, Speed, Angle, AngleVelocity, FuelLevel, FuelConsumption. Снимок и экран используют Ship.CreateSnapshot(). За изменение топлива отвечает игровая команда.

Снимок v1 содержит formatVersion, generation, games[].gameId/generation/state и routes по gameId. В state.objects тот же набор полей корабля. Для старых записей без углов и топлива значения по умолчанию равны нулю. После дренирования state.pendingCommands пуст. При импорте описания ожидающих команд должны соответствовать игре, поколению, фабрике и квоте, без resultChannelId. Они ставятся раньше нового HTTP-входа. Владелец worker-N должен существовать в конфигурации. Владелец определяется по GameProxy после возврата квантов и завершения всех переносов.

При восстановлении объекта formatVersion=1 поле angleDenominator задаёт общий положительный знаменатель для direction и angularVelocity. При отсутствии поля используется 360. В конфигурации сервера Direction и AngleVelocity задаются парами [значение, знаменатель], совместимыми с агрегатом. Замена воркера обновляет только прямые маршруты к прежнему экземпляру, сохраняя адреса через прокси.

## Перенос одной игры между серверами (АР-11)

[Контракты](../SpaceBattle.Lib/Server/Migration/RemoteMigrationContracts.cs) определяют сообщения и исходы операции. HTTP включается секцией Migration. `GameMigrationPackage` содержит ID операции, игры и обоих серверов, поколение игры, версию формата и `GameStateSnapshotDto`. Источник завершает принятые команды до отправки. Получатель проверяет адрес и версию через `ValidateFor`, затем проверяет содержимое снимка штатным валидатором и сам выбирает воркер.

| Ответ для того же operationId | Результат | Действие источника |
| --- | --- | --- |
| Accepted, AlreadyAccepted или статус Completed | Completed | Передать маршрут получателю и пересылать поздние команды с исходным commandId |
| Подтверждённый Rejected | Rejected | Возобновить игру у себя |
| Тайм-аут, чужое подтверждение или NotFound | Indeterminate | Оставить игру на паузе и повторить запрос статуса. Пакет ещё может быть в пути |

Внутренние маршруты требуют заголовок X-Migration-Key. Базовый путь — `/internal/transfers`. Все POST с телом используют JSON. Действует общий предел Kestrel 16 КиБ.

| Метод и суффикс | Назначение |
| --- | --- |
| POST /start | На источнике передать gameId и targetServerId. Ответ MigrationResult со строковым status и operationId |
| GET без суффикса | Незавершённые экспорты источника, словарь gameId → operationId |
| POST без суффикса | На получателе принять GameMigrationPackage. Статусы RemoteMigrationAck — 0 Accepted, 1 AlreadyAccepted, 2 Rejected |
| GET /{operationId} | Решение получателя без изменения состояния. 0 NotFound, 1 Completed, 2 Rejected |
| POST /{operationId}/reconcile | На источнике запросить решение получателя и применить его один раз |
| POST /{operationId}/resolve | На получателе зафиксировать окончательный отказ для неизвестной операции. Существующее решение сохраняется |
| POST /commands | Получить RemoteCommandEnvelope и вернуть результат локального приёма без дальнейшей пересылки |

Во время паузы POST /commands возвращает 409. После подтверждения старый адрес отвечает 202 только после приёма владельцем. GET /games по умолчанию перечисляет локальные игры. С includeProxies=true добавляются записи с proxied=true. GET /games/{id}/state показывает serverId владельца. Старый адрес обслуживает также mode, start, exit и программы. Управление переносом остаётся на владельце.

Для resultChannelId источник до отправки резервирует места под все результаты. Недоступный канал даёт 409, нехватка мест или исчерпание общей квоты LateCommandCapacity даёт 429. Внутренние маршруты /internal/transfers/play требуют авторизации и обслуживают только локальную игру. POST /execute внутри этой группы выдаёт NDJSON с решением о приёме и затем результатами по commandId. Временный канал владельца расходует его лимит соединений и ёмкость канала. Идентификатор клиентского канала остаётся на источнике.

При потере ответа о приёме источник возвращает 502. При обрыве потока после подтверждения или по истечении 30 секунд для недостающих результатов исходный канал получает status=unknown с кодом result_unavailable. Команда могла выполниться. Автоматического повтора игровых команд и воспроизведения после отключения клиента нет. Пересылка ограничена одним переходом. Общий FIFO между адресами и exactly-once не гарантируются.

TimeoutMilliseconds по умолчанию равен 5000. Отмена ожидания кванта до отправки снимает паузу (504). При Indeterminate вызвать reconcile. Если пакет не дошёл и решение неизвестно, оператор может выполнить resolve на получателе, затем reconcile на источнике в рамках тех же двух процессов. После перезапуска эти решения утрачиваются.

Для локального монитора `POST /monitor/transfer` сначала проверяет доступность защищённого GET статуса со свежим ID. Сбой этой проверки возвращает 502 до паузы. Пока выполняется программа, новый экспорт отклоняется (409). Поле `mode` пакета содержит `name` и `opponent`, отсутствие поля означает realtime/manual. При отказе исходный режим возобновляется.

Поле `initialObjects` пакета переноса содержит стартовые параметры для следующего start. Поле `state.objects` содержит текущее состояние для продолжения игры. Наборы ID должны совпадать. Повтор операции должен включать ту же стартовую расстановку. Пакеты без `initialObjects` принимаются с прежней семантикой старта из состояния на момент передачи. Для сохранения исходной расстановки обе стороны должны поддерживать поле.

**Граница боя по ADR-027.** POST на `/games/{id}/start`, `exit` и `mode` возвращает 200 после исполнения перехода владельцем. Переход занимает одно место в очереди. Нехватка места даёт 429. Во время перехода приём новой команды закрыт (409). Ошибка проверки правил даёт 400 до отмены активного режима.

**Программа по ADR-027.** До 202 для `POST /games/{id}/program` проверяются 1–50 шагов, резервируются места под все результаты при указанном канале и под все шаги у воркера. Первый шаг поступает в очередь сразу, следующие подаются с интервалом 450 мс. Отсутствующий канал даёт 409, нехватка мест — 429. При отказе нет выданных ID и выполненного префикса. Шаги могут перемежаться с другими командами. При отмене ещё не поданных шагов каждый такой ID получает `failed` с кодом `program_cancelled` на действующем канале. Уже поданные шаги сохраняют обычную отчётность. Без канала клиенту возвращается только решение о приёме. Гарантий доставки при разрыве связи или аварии процесса нет.

После Indeterminate монитор выполняет одну сверку. При NotFound он один раз повторяет исходный пакет с прежним ID. Пока нет решения, `GET /games/{id}/state` сообщает `exportTarget`, повторный POST монитора для той же пары игры и цели продолжает сверку. Кнопка «Сверить перенос» использует /monitor/pending и POST /monitor/resolve/{operationId} для подтверждения приёма или окончательного отказа на получателе. Смена режима и запуск программы в этот период возвращают 409. Внутренний `/reconcile` по-прежнему только запрашивает решение и применяет его.

### Сессия в снимке сервера v1

У записи игры есть необязательное поле `session`. Оно содержит `mode` (имя и тип соперника), `initialObjects` для нового старта и `outcome` (статус, победитель, проигравший, причина и время завершения). Текущие параметры остаются в `state.objects`. Без `session` применяется прежний режим realtime/manual с исходной расстановкой из загруженных объектов.

Для `finished` требуется исход won, lost или exited без ожидающих команд. Команда, программа и смена режима отклоняются с HTTP 400. Новый бой запускает администратор через `POST /games/{id}/start`. При штатном сохранении шаги программы, ещё не переданные в очередь, отменяются с `program_cancelled` по ADR-030. Межсерверный пакет активной игры остаётся отдельным контрактом.

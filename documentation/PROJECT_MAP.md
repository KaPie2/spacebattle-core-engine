# Карта проекта и зависимостей

База: `43b553e`, ветка `feature_ioc`, плюс незакоммиченная реализация М2б/М3б от 11.12.2026. Состояние/разрывы — [CURRENT_STATE.md](CURRENT_STATE.md), точные ключи — [CONTRACTS.md](CONTRACTS.md). Все пути ниже относительны этому документу. Каталог не равен namespace: почти всё ядро использует `SpaceBattle.Lib`, серверные DTO/фабрика — `SpaceBattle.Lib.Server`.

## Маршруты чтения по задаче

| Задача | Сначала открыть | Затем тесты | Требования / навык |
| --- | --- | --- | --- |
| П5, проверка полного объёма | [Аудит и репетиция](p5/AUDIT.md) | [Регистрация в scope игры](../SpaceBattle.Lib.Tests/Server/GameScopeFactoryTests.cs), [исполнение](../SpaceBattle.Lib.Tests/Threading/GameExecutorTests.cs), [HTTP](../SpaceBattle.Lib.Tests/Server/HttpServerTests.cs) | БТ-01…09, АР-01…12, ЯД-01…09, НФ-01…05 |
| Граница боя и программа | [Переход](../SpaceBattle.Lib/Server/Runtime/GameTransitions.cs), [резерв шагов](../SpaceBattle.Lib/Server/Submission/AdmittedProgram.cs), [режимы](../SpaceBattle.Server/Modes/GameModeState.cs) | [HTTP и прокси](../SpaceBattle.Lib.Tests/Server/SessionAdmissionTests.cs) | АР-03/05/06, ADR-027, server-contracts |
| Движение/поворот | [Commands](../SpaceBattle.Lib/Commands), [GameObjects](../SpaceBattle.Lib/GameObjects), [Geometry](../SpaceBattle.Lib/Geometry) | [Commands](../SpaceBattle.Lib.Tests/Commands), [Geometry](../SpaceBattle.Lib.Tests/Geometry) | ЯД-01/02/03/04; SOLID, testing |
| Длительное действие | [Регистрация старта](../SpaceBattle.Lib/IoC/RegisterIoCDependencyActionsStart.cs), [цикл](../SpaceBattle.Lib/Commands/ContinuousAction.cs), [остановка](../SpaceBattle.Lib/IoC/RegisterIoCDependencyActionsStop.cs) | [Очередь, scope и воркер](../SpaceBattle.Lib.Tests/IoC/ContinuousActionTests.cs) | ЯД-05, ADR-031, ioc-scopes, testing |
| Регистрация новой команды/макро | [IoC](../SpaceBattle.Lib/IoC), [CreateMacroCommandStrategy](../SpaceBattle.Lib/Commands/CreateMacroCommandStrategy.cs) | [IoC](../SpaceBattle.Lib.Tests/IoC), [CreateMacroCommandStrategyTests](../SpaceBattle.Lib.Tests/Commands/CreateMacroCommandStrategyTests.cs) | АР-01/02, ЯД-04; ioc-scopes |
| Ошибка/retry/scope | [GameScopeFactory](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs), [router](../SpaceBattle.Lib/IoC/ExceptionhandlerRouter.cs), [объяснение](exception-handling-module.md) | [ExceptionHandlerRouterTests](../SpaceBattle.Lib.Tests/ExceptionHandlerRouterTests.cs), [регистрации](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyExceptionHandlerTests.cs), [RepeatOnceCommandTests](../SpaceBattle.Lib.Tests/RepeatOnceCommandTests.cs) | АР-07/08, ЯД-07; ioc-scopes |
| Кодогенерация | [CodeGeneration](../SpaceBattle.Lib/CodeGeneration), особенно [Templates](../SpaceBattle.Lib/CodeGeneration/Templates) | [CodeGeneration](../SpaceBattle.Lib.Tests/CodeGeneration), [интеграция](../SpaceBattle.Lib.Tests/Integration/GameThreadIntegrationTests.cs) | АР-02, ЯД-06; ioc-scopes, testing |
| Очереди/квант/справедливость | [GameWorker](../SpaceBattle.Lib/Threading/GameWorker.cs), [ScheduledGame](../SpaceBattle.Lib/Threading/ScheduledGame.cs), [GameScheduler](../SpaceBattle.Lib/Threading/GameScheduler.cs) | [GameWorkerTests](../SpaceBattle.Lib.Tests/Threading/GameWorkerTests.cs), [GameSchedulerTests](../SpaceBattle.Lib.Tests/Threading/GameSchedulerTests.cs) | АР-03/04/05; server-contracts |
| Маршрутизация/сеть | [CommandSubmission](../SpaceBattle.Lib/Server/Submission/CommandSubmission.cs), [GameCommandRouter](../SpaceBattle.Lib/Threading/GameCommandRouter.cs), [IWorkerInbox](../SpaceBattle.Lib/Threading/IWorkerInbox.cs) | [CommandSubmissionTests](../SpaceBattle.Lib.Tests/Server/CommandSubmissionTests.cs), [GameCommandRouterTests](../SpaceBattle.Lib.Tests/Threading/GameCommandRouterTests.cs) | АР-05/06/07, ВОП-01…05; server-contracts |
| WebSocket/результаты | [CommandResults](../SpaceBattle.Lib/Server/Submission/CommandResults.cs), [каналы и WS](../SpaceBattle.Server/Results), [ServerApplication](../SpaceBattle.Server/Hosting/ServerApplication.cs) | [WebSocketServerTests](../SpaceBattle.Lib.Tests/Server/WebSocketServerTests.cs), [CommandResultTests](../SpaceBattle.Lib.Tests/Server/CommandResultTests.cs) | АР-05/06/07/08, ADR-015; server-contracts, testing |
| Жизненный цикл потока | [GameThread](../SpaceBattle.Lib/Threading/GameThread.cs), [CommandExecution](../SpaceBattle.Lib/Threading/CommandExecution.cs) | [GameThreadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadTests.cs), [нагрузка](../SpaceBattle.Lib.Tests/Threading/GameThreadLoadTests.cs) | АР-08; server-contracts |
| Снимки/миграция | [DTO и сериализатор](../SpaceBattle.Lib/Server/Submission/CommandSubmission.cs), [фабрика scope](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs) | [JsonServerSnapshotSerializerTests](../SpaceBattle.Lib.Tests/Server/JsonServerSnapshotSerializerTests.cs); тестов миграции в этой базе нет | АР-09/10/11; server-contracts |
| Коллизии | [Таблица](../SpaceBattle.Lib/Collisions/CollisionMaskTable.cs), [проверка пути](../SpaceBattle.Lib/Collisions/BitmaskCollisionChecker.cs), [сборка шагов](../SpaceBattle.Server/Composition/ConfiguredGameFactory.cs) | [Collisions](../SpaceBattle.Lib.Tests/Collisions), [серверные траектории](../SpaceBattle.Lib.Tests/Server/CombatBoundaryTests.cs) | ЯД-09, SOLID, testing |
| CI/покрытие | [workflow](../.github/workflows/ci.yml), [проверка Cobertura](../scripts/check_coverage.py), [TESTING](TESTING.md) | [Пограничные значения и ошибки отчёта](../scripts/tests/test_check_coverage.py) | НФ-01/02, К2, testing |
| Новое требование/продолжение | [Правила требований](REQUIREMENTS_POLICY.md), [спецификация](PROJECT_SPEC.md), [контекст](context/current.md) | Проверки затронутого модуля | context |

Имена навыков полностью раскрыты в [AGENTS.md](../AGENTS.md). Поиск символа: `rg -n 'SymbolName' SpaceBattle.Lib SpaceBattle.Lib.Tests`. Не искать по `bin/`, `obj/`, `artifacts/`.

## Реальные зависимости модулей

Стрелка означает «использует». Это логические каталоги одной библиотеки, а не отдельные сборки.

```mermaid
flowchart TD
  Tests[SpaceBattle.Lib.Tests] --> Lib[SpaceBattle.Lib]
  Tests --> Host[SpaceBattle.Server]
  Host --> Lib
  Host --> RuntimeHost[GameServerRuntime]
  RuntimeHost --> Threading
  Commands[Commands] --> Objects[GameObjects interfaces]
  Objects --> Geometry[Geometry]
  IoC[IoC registrations] --> Commands
  IoC --> Runtime[Common core.dll and scopes.dll]
  Codegen[CodeGeneration] --> Runtime
  Codegen --> Roslyn[Microsoft.CodeAnalysis.CSharp]
  Codegen --> Templates[TXT templates]
  Collision[Collisions] --> Objects
  Collision --> Runtime
  Threading[Threading] --> Command[ICommand]
  Threading --> Receiver[ICommandReceiver and IWorkerInbox]
  Scope[Server GameScopeFactory] --> Runtime
  Scope --> Command
  Submission[Server CommandSubmissionService] --> Factory[IGameCommandFactory]
  Submission --> Registry[IGameReceiverRegistry]
  Registry --> Receiver
```

`SpaceBattle.sln` содержит Lib, Server и Tests. У Lib есть Roslyn 5.9.0 и ссылки на две учебные DLL. `System.Text.Json` используется серверными DTO. ASP.NET Core хост реализован в SpaceBattle.Server; сохранение и надзор описаны ниже в разделе feature/server-resilience.

## Путь исполнения: имеющиеся части и недостающие связи

```mermaid
flowchart LR
  Network[HTTP POST /commands] --> Service[CommandSubmissionService]
  Service --> Validator[ICommandRequestValidator]
  Service --> Factory[IGameCommandFactory]
  Service --> Registry[IGameReceiverRegistry]
  Registry --> Receive[ICommandReceiver.Receive]
  Receive --> RuntimeHost[GameServerRuntime] --> Router[GameCommandRouter]
  Router --> Inbox[IWorkerInbox.TryEnqueue]
  Inbox --> Deliver[GameWorker DeliverCommand]
  Deliver --> Game[ScheduledGame queue]
  Deliver --> Scheduler[GameScheduler]
  Scheduler --> Quantum[ScheduledGame.Execute quantum]
  Quantum --> Execute[ICommand.Execute in game scope]
  Execute --> Result[ReportingCommand: result by commandId]
  Result --> Channel[Reserved result channel]
  Channel --> Sender[Async WebSocket sender]
```

При resultChannelId сервис приёма резервирует место до передачи в runtime и создаёт ReportingCommand. Она исполняет исходную команду и реакцию внутри игрового scope, затем публикует неизменяемый DTO; отдельный sender отправляет его по WS. Без канала остаётся прежний HTTP-путь. `GameServerRuntime` связывает registry с router, передаёт отказы, ограничивает весь незавершённый backlog на воркер и собирает GameThread/GameWorker. Игровые зависимости разрешаются при исполнении в scope игры; квант оборачивается ScopedGameCommand через GameScopeFactory.Execute. Результаты сетевых тестов см. в CURRENT_STATE.

## Три очереди: кто владеет чем

| Структура | Содержимое | Кто обращается | Ограничение сегодня |
| --- | --- | --- | --- |
| GameWorker._inbox | Команды доставки/управления для разных игр | Внешние producer через TryEnqueue; worker читает | BlockingCollection может быть bounded; TryAdd не ждёт место |
| ScheduledGame._commands | Игровые команды одной игры | После передачи worker только её владелец | Queue без лимита; внешний параллельный Receive недопустим |
| GameScheduler._readyGames и _slots | Готовые слоты и их состояния | Только диспетчер | Round-robin, снятие готового слота при переносе |

Отдельно `ResultChannel` хранит неизменяемые результаты, не игровые команды. Лимит включает зарезервированные будущие результаты, очередь и текущую отправку. Воркеры публикуют через TryWrite, один async sender читает; переполнение отклоняет новый HTTP-запрос до принятия команды. Этот лимит не заменяет квоту runtime.

При переносе [GameProxy](../SpaceBattle.Lib/Server/Runtime/WorkerTransfers.cs) сохраняет поздние команды в Moving.Late в пределах квоты источника. Старый receiver продолжает использовать тот же прокси. [WorkerEndpoints](../SpaceBattle.Server/Http/WorkerEndpoints.cs) предоставляет оператору просмотр воркеров и ручной перенос. GameWorker.TryRequestRelease и GameScheduler.Release снимают игру на границе кванта. См. [проверки владения](../SpaceBattle.Lib.Tests/Threading/WorkerTransferTests.cs) и [сквозные тесты](../SpaceBattle.Lib.Tests/Server/WorkerTransferHttpTests.cs).

Между процессами [RemoteGameProxy](../SpaceBattle.Server/Migration/RemoteGameProxy.cs) обслуживает старый адрес после подтверждения. [ProxyResultStream](../SpaceBattle.Server/Migration/ProxyResultStream.cs) возвращает решение и результаты с владельца. Проверки — [два процесса](../SpaceBattle.Lib.Tests/Server/RemoteTransferProcessTests.cs) и [квота канала](../SpaceBattle.Lib.Tests/Server/ServerExportTests.cs).

[WorkerBalancingService](../SpaceBattle.Server/Hosting/WorkerBalancingService.cs) передаёт снимки в [WorkerBalancer и SpareExecutorStrategy](../SpaceBattle.Lib/Server/Runtime/WorkerBalancing.cs). GameServerRuntime.TryBalanceAsync проверяет предложение перед общей передачей через GameProxy. [Тесты стратегии](../SpaceBattle.Lib.Tests/Threading/WorkerBalancingTests.cs) используют управляемое время.

## Радиус изменения

| Меняется | Что проверить рядом |
| --- | --- |
| IMovingObject / IRotatingObject | Команды, атрибуты, шаблоны, IoC-ключи, codegen-тесты, коллизии и integration |
| IoC-ключ или его тип результата | Все producer/consumer через `rg`, регистрации per-scope, ошибки отсутствия ключа |
| ICommandReceiver / результат доставки | SendCommand, Actions.Start, retry, GameThread, ScheduledGame, Submission и будущий транспорт |
| GameWorker / ScheduledGame | Scheduler, router, квант, порядок ошибок, владение и полный backlog |
| DTO / generation / commandId | Валидация, фабрика, будущие оба транспорта, результаты, снимки/миграция |
| Шаблон адаптера | Генерация, реальная компиляция, выполнение getter/setter, регистрация App.ICommand |
| Политика остановки | Приём, очередь игры и inbox, retry, ожидание потоков, snapshot, supervision |
| Путь/тип/контракт | Этот документ, CONTRACTS, целевые тесты, сводка состояния и запись контекста |

## Что не искать как готовую реализацию

В feature/server-resilience нет переноса GameProxy из №60 и агрегата Ship из №53. `StopCommand` — остановка вложенного действия. `NVector` расположен в файле `Geometry/Vector.cs`, `RepeatOnceCommand` — в `IoC/RepeatedCommand.cs`, DTO/интерфейсы/сериализатор — совместно в `Server/Submission/CommandSubmission.cs`.


## HTTP-хост в рабочем дереве

- [Проверка ролей](../SpaceBattle.Server/Http/MonitorAccess.cs) и [тесты доступа](../SpaceBattle.Lib.Tests/Server/MonitorAccessTests.cs).
- [Правила, DSL и аргументы команд](../SpaceBattle.Lib.Tests/Server/RuleBoundaryTests.cs), [запуск сервера и LaptopDemo](../SpaceBattle.Lib.Tests/Server/ServerConfigurationTests.cs).
- [Режимы игры и бот](../SpaceBattle.Lib.Tests/Server/ModeBoundaryTests.cs), [стрельба и столкновения](../SpaceBattle.Lib.Tests/Server/CombatBoundaryTests.cs), [здоровье и очередь в снимках](../SpaceBattle.Lib.Tests/Server/SnapshotBoundaryTests.cs).
- [Права после переноса, отказы прокси и резервирование результатов](../SpaceBattle.Lib.Tests/Server/ProxyBoundaryTests.cs) проверяются через локальные HTTP-серверы.
- Вход и запуск: [Program](../SpaceBattle.Server/Program.cs), [CommandEndpoint](../SpaceBattle.Server/Http/CommandEndpoint.cs), [инструкция запуска](../README.md).
- Сборка и конфигурация: [ServerApplication](../SpaceBattle.Server/Hosting/ServerApplication.cs), [ConfiguredGameFactory](../SpaceBattle.Server/Composition/ConfiguredGameFactory.cs), [GameServerOptions](../SpaceBattle.Server/Configuration/GameServerOptions.cs).
- [GameServerLifetime](../SpaceBattle.Server/Hosting/GameServerLifetime.cs) запускает и останавливает [GameServerRuntime](../SpaceBattle.Lib/Server/Runtime/GameServerRuntime.cs). Переходы [WorkerHost](../SpaceBattle.Lib/Server/Runtime/WorkerHost.cs) проверяются в [WorkerLifecycleTests](../SpaceBattle.Lib.Tests/Threading/WorkerLifecycleTests.cs).
- Проверка сети, scopes, перегрузки и завершения: [HttpServerTests](../SpaceBattle.Lib.Tests/Server/HttpServerTests.cs).

- Результаты: [ResultChannelRegistry](../SpaceBattle.Server/Results/ResultChannelRegistry.cs) владеет каналами, [ResultChannel](../SpaceBattle.Server/Results/ResultChannel.cs) — резервами/буфером, [ResultWebSocketSession](../SpaceBattle.Server/Results/ResultWebSocketSession.cs) — sender/receiver и их завершением. [WebSocketServerTests](../SpaceBattle.Lib.Tests/Server/WebSocketServerTests.cs) расширяет partial-класс HttpServerTests и использует тот же тестовый хост.

## Диспетчеризация и executor pool (ADR-020)

[GameSlot](../SpaceBattle.Lib/Threading/GameSlot.cs) хранит Empty/Ready/Running и поступления во время исполнения. [GameScheduler](../SpaceBattle.Lib/Threading/GameScheduler.cs) выдаёт и возвращает эксклюзивный квант. [GameExecutorPool](../SpaceBattle.Lib/Threading/GameExecutorPool.cs) содержит фиксированные потоки, mailbox на один квант и события завершения. GameWorker обрабатывает события на диспетчере; GameServerRuntime запускает и присоединяет весь пул.

[GameExecutorTests](../SpaceBattle.Lib.Tests/Threading/GameExecutorTests.cs) проверяет владение, FIFO, scopes, backlog, остановку и фатальный сбой; HTTP/WebSocket тестируются с двумя executor-ами на одном воркере. База — main fa5dccb, без supervisor/recovery и межсерверного переноса из отдельных PR.

## Ветка feature/server-resilience, база main 27a1ca2

- [WorkerHost](../SpaceBattle.Lib/Server/Runtime/WorkerHost.cs) управляет пулом и учётом принятых команд. [WorkerSupervisor](../SpaceBattle.Lib/Threading/WorkerSupervisor.cs) меняет владельца после join. [GameExecutorTests](../SpaceBattle.Lib.Tests/Threading/GameExecutorTests.cs) блокирует второго исполнителя при аварии.
- [ServerRecoveryBootstrap](../SpaceBattle.Server/Composition/ServerRecoveryBootstrap.cs) связывает [строителей снимка](../SpaceBattle.Lib/Server/Snapshots/ServerSnapshotBuilders.cs) с конфигурацией и игровыми scopes. Сквозные сценарии — [ServerRecoveryHttpTests](../SpaceBattle.Lib.Tests/Server/ServerRecoveryHttpTests.cs).
- [StateEndpoints](../SpaceBattle.Server/Http/StateEndpoints.cs) объединяет метрики runtime и опубликованные копии ConfiguredGameFactory. [Журнал](../SpaceBattle.Server/wwwroot/monitor.js) опрашивает API и принимает результаты WebSocket. Запуск описан в [README](../README.md).

## Совместная проверка задач 1–3

[WorkerSupervision](../SpaceBattle.Lib/Server/Runtime/WorkerSupervision.cs) связывает надзор с текущими назначениями [WorkerTransfers](../SpaceBattle.Lib/Server/Runtime/WorkerTransfers.cs). [ConfiguredGameFactory](../SpaceBattle.Server/Composition/ConfiguredGameFactory.cs) подключает Ship в новом и восстановленном scope. [TransferRecoveryTests](../SpaceBattle.Lib.Tests/Server/TransferRecoveryTests.cs) проверяют обе стороны переноса, сбой и JSON.

## П4. Межсерверный перенос

- [Монитор](../SpaceBattle.Server/wwwroot/monitor.js) использует exportTarget из [состояния](../SpaceBattle.Server/Http/StateEndpoints.cs) для повторной сверки. [Реестр режимов](../SpaceBattle.Server/Modes/GameModeState.cs) приостанавливает режим на время экспорта. [Пакет](../SpaceBattle.Lib/Server/Migration/RemoteMigrationContracts.cs) переносит режим и соперника.

- [ServerTransfers](../SpaceBattle.Lib/Server/Runtime/ServerTransfers.cs) отвечает за паузу, снятие назначения и установку сессии. [Координатор](../SpaceBattle.Lib/Server/Migration/RemoteMigrationCoordinator.cs) применяет подтверждение и результат сверки.
- [ServerMigrationService](../SpaceBattle.Server/Migration/ServerMigrationService.cs) связывает состояние Ship с локальными маршрутами и решениями получателя. [Внутренние маршруты](../SpaceBattle.Server/Migration/MigrationEndpoints.cs) и [HTTP-клиент](../SpaceBattle.Server/Migration/HttpMigrationTransport.cs) подключаются в Program.
- [ServerExportTests](../SpaceBattle.Lib.Tests/Server/ServerExportTests.cs) проверяют балансировку, supervisor и снимок. [RemoteTransferProcessTests](../SpaceBattle.Lib.Tests/Server/RemoteTransferProcessTests.cs) запускают процессы и моделируют потерю подтверждения.

[Угол](../SpaceBattle.Lib/Geometry/Angle.cs), [скорость корабля](../SpaceBattle.Lib/GameObjects/Ship.cs) и [проекция на курс](../SpaceBattle.Lib/Commands/ShipRulePolicies.cs) проверяются в [AngleTests](../SpaceBattle.Lib.Tests/Geometry/AngleTests.cs) и [HeadingTests](../SpaceBattle.Lib.Tests/Server/HeadingTests.cs).

[MoveShipCommand](../SpaceBattle.Lib/Commands/MoveShipCommand.cs) обновляет Ship после фиксации словаря в [TransactionManager](../SpaceBattle.Lib/Transactions/TransactionManager.cs). Отказы записи проверяют [MoveShipCommandTests](../SpaceBattle.Lib.Tests/Commands/MoveShipCommandTests.cs) и [TransactionTests](../SpaceBattle.Lib.Tests/Transactions/TransactionTests.cs).

[Сессия боя в снимке](../SpaceBattle.Lib/Server/Snapshots/ServerSnapshotContracts.cs) восстанавливается через [ServerRecoveryBootstrap](../SpaceBattle.Server/Composition/ServerRecoveryBootstrap.cs) и [GameModeRegistry](../SpaceBattle.Server/Modes/GameModeState.cs). Проверки — [SessionRecoveryTests](../SpaceBattle.Lib.Tests/Server/SessionRecoveryTests.cs).

Явный угол поворота переводится в деления в [RegisterIoCDependencyShip](../SpaceBattle.Lib/IoC/RegisterIoCDependencyShip.cs). Стартовые объекты передаёт [ServerMigrationService](../SpaceBattle.Server/Migration/ServerMigrationService.cs) в [GameMigrationPackage](../SpaceBattle.Lib/Server/Migration/RemoteMigrationContracts.cs).

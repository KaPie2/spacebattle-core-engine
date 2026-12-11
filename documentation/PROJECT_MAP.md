# Карта проекта и зависимостей

Проверено по `b802466` от 10.12.2026. Состояние/разрывы — [CURRENT_STATE.md](CURRENT_STATE.md), точные ключи — [CONTRACTS.md](CONTRACTS.md). Все пути ниже относительны этому документу. Каталог не равен namespace: почти всё ядро использует `SpaceBattle.Lib`, серверные DTO/фабрика — `SpaceBattle.Lib.Server`.

## Маршруты чтения по задаче

| Задача | Сначала открыть | Затем тесты | Требования / навык |
| --- | --- | --- | --- |
| Движение/поворот | [Commands](../SpaceBattle.Lib/Commands), [GameObjects](../SpaceBattle.Lib/GameObjects), [Geometry](../SpaceBattle.Lib/Geometry) | [Commands](../SpaceBattle.Lib.Tests/Commands), [Geometry](../SpaceBattle.Lib.Tests/Geometry) | ЯД-01/02/03/04; SOLID, testing |
| Регистрация новой команды/макро | [IoC](../SpaceBattle.Lib/IoC), [CreateMacroCommandStrategy](../SpaceBattle.Lib/Commands/CreateMacroCommandStrategy.cs) | [IoC](../SpaceBattle.Lib.Tests/IoC), [CreateMacroCommandStrategyTests](../SpaceBattle.Lib.Tests/Commands/CreateMacroCommandStrategyTests.cs) | АР-01/02, ЯД-04; ioc-scopes |
| Ошибка/retry/scope | [GameScopeFactory](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs), [router](../SpaceBattle.Lib/IoC/ExceptionhandlerRouter.cs), [объяснение](exception-handling-module.md) | [ExceptionHandlerRouterTests](../SpaceBattle.Lib.Tests/ExceptionHandlerRouterTests.cs), [регистрации](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyExceptionHandlerTests.cs), [RepeatOnceCommandTests](../SpaceBattle.Lib.Tests/RepeatOnceCommandTests.cs) | АР-07/08, ЯД-07; ioc-scopes |
| Кодогенерация | [CodeGeneration](../SpaceBattle.Lib/CodeGeneration), особенно [Templates](../SpaceBattle.Lib/CodeGeneration/Templates) | [CodeGeneration](../SpaceBattle.Lib.Tests/CodeGeneration), [интеграция](../SpaceBattle.Lib.Tests/Integration/GameThreadIntegrationTests.cs) | АР-02, ЯД-06; ioc-scopes, testing |
| Очереди/квант/справедливость | [GameWorker](../SpaceBattle.Lib/Threading/GameWorker.cs), [ScheduledGame](../SpaceBattle.Lib/Threading/ScheduledGame.cs), [GameScheduler](../SpaceBattle.Lib/Threading/GameScheduler.cs) | [GameWorkerTests](../SpaceBattle.Lib.Tests/Threading/GameWorkerTests.cs), [GameSchedulerTests](../SpaceBattle.Lib.Tests/Threading/GameSchedulerTests.cs) | АР-03/04/05; server-contracts |
| Маршрутизация/сеть | [CommandSubmission](../SpaceBattle.Lib/Server/Submission/CommandSubmission.cs), [GameCommandRouter](../SpaceBattle.Lib/Threading/GameCommandRouter.cs), [IWorkerInbox](../SpaceBattle.Lib/Threading/IWorkerInbox.cs) | [CommandSubmissionTests](../SpaceBattle.Lib.Tests/Server/CommandSubmissionTests.cs), [GameCommandRouterTests](../SpaceBattle.Lib.Tests/Threading/GameCommandRouterTests.cs) | АР-05/06/07, ВОП-01…05; server-contracts |
| Жизненный цикл потока | [GameThread](../SpaceBattle.Lib/Threading/GameThread.cs), [CommandExecution](../SpaceBattle.Lib/Threading/CommandExecution.cs) | [GameThreadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadTests.cs), [нагрузка](../SpaceBattle.Lib.Tests/Threading/GameThreadLoadTests.cs) | АР-08; server-contracts |
| Снимки/миграция | [DTO и сериализатор](../SpaceBattle.Lib/Server/Submission/CommandSubmission.cs), [фабрика scope](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs) | [JsonServerSnapshotSerializerTests](../SpaceBattle.Lib.Tests/Server/JsonServerSnapshotSerializerTests.cs); тестов миграции в этой базе нет | АР-09/10/11; server-contracts |
| Коллизии | [Collisions](../SpaceBattle.Lib/Collisions), IMovingObject/Geometry | [Collisions](../SpaceBattle.Lib.Tests/Collisions) | ЯД-09; SOLID, testing |
| CI/покрытие | [workflow](../.github/workflows/ci.yml), [csproj тестов](../SpaceBattle.Lib.Tests/SpaceBattle.Lib.Tests.csproj), [TESTING](TESTING.md) | Отчёт Coverlet конкретного запуска; строгий gate — задача К2 | НФ-01/02; testing |
| Новое требование/продолжение | [Правила требований](REQUIREMENTS_POLICY.md), [спецификация](PROJECT_SPEC.md), [контекст](context/current.md) | Проверки затронутого модуля | context |

Имена навыков полностью раскрыты в [AGENTS.md](../AGENTS.md). Поиск символа: `rg -n 'SymbolName' SpaceBattle.Lib SpaceBattle.Lib.Tests`. Не искать по `bin/`, `obj/`, `artifacts/`.

## Реальные зависимости модулей

Стрелка означает «использует». Это логические каталоги одной библиотеки, а не отдельные сборки.

```mermaid
flowchart TD
  Tests[SpaceBattle.Lib.Tests] --> Lib[SpaceBattle.Lib]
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

`SpaceBattle.sln` содержит только Lib и Tests. У Lib есть Roslyn 5.9.0 и ссылки на две учебные DLL. `System.Text.Json` используется серверными DTO. Хост, транспорт, persistence и supervision ещё не являются отдельными проектами/реализациями.

## Путь исполнения: имеющиеся части и недостающие связи

```mermaid
flowchart LR
  Network[HTTP / WebSocket: план] -.-> Service[CommandSubmissionService]
  Service --> Validator[ICommandRequestValidator]
  Service --> Factory[IGameCommandFactory]
  Service --> Registry[IGameReceiverRegistry]
  Registry --> Receive[ICommandReceiver.Receive]
  Receive -.-> Router[GameCommandRouter]
  Router --> Inbox[IWorkerInbox.TryEnqueue]
  Inbox --> Deliver[GameWorker DeliverCommand]
  Deliver --> Game[ScheduledGame queue]
  Deliver --> Scheduler[GameScheduler]
  Scheduler --> Quantum[ScheduledGame.Execute quantum]
  Quantum --> Execute[ICommand.Execute in game scope]
  Execute -.-> Result[Result by commandId: план]
```

Пунктир — отсутствующая интеграция/план, не готовая связь. `CommandSubmissionService` сегодня вызывает фабрику и receiver синхронно. Router отдельно возвращает `Accepted/GameNotFound/QueueFull`; адаптер между контрактами ещё требуется. Иначе можно потерять отказ или создать команду в неправильном scope.

`GameThread` создаёт OS-thread, его стандартная стратегия читает `BlockingCollection<ICommand>`. `GameWorker` сам не создаёт поток: владелец вызывает `RunIteration`. Хост должен связать стратегию потока с итерацией воркера. `ScheduledGame` получает функцию `inGameScope`; это точка интеграции с `GameScopeFactory.Execute`, а не доказательство уже готовой сборки.

## Три очереди: кто владеет чем

| Структура | Содержимое | Кто обращается | Ограничение сегодня |
| --- | --- | --- | --- |
| GameWorker._inbox | Команды доставки/управления для разных игр | Внешние producer через TryEnqueue; worker читает | BlockingCollection может быть bounded; TryAdd не ждёт место |
| ScheduledGame._commands | Игровые команды одной игры | После передачи worker только её владелец | Queue без лимита; внешний параллельный Receive недопустим |
| GameScheduler._readyGames + _queuedGames | Ссылки на готовые игры, без дублей по ссылке | Только worker | Round-robin; не хранит копии команд |

`GameProxy._pendingCommands` и `_forwarding` относятся к отдельному PR №52; в этой базе их нет. Их наличие само по себе не дефект. Не удалять очередь по названию без анализа владения, доставки и тестов.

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

На базовом SHA нет отдельного `Server`-хоста, HTTP/WebSocket endpoint, GameProxy, supervisor, восстановления JSON в работающий сервер, агрегата Ship, Fuel/TransactionManager, SoftStopCommand/HardStopCommand. `StopCommand` — остановка вложенного действия. `NVector` расположен в файле `Geometry/Vector.cs`, `RepeatOnceCommand` — в `IoC/RepeatedCommand.cs`, DTO/интерфейсы/сериализатор — совместно в `Server/Submission/CommandSubmission.cs`.


## Следующее объединение с серверной веткой

В [PR №55](https://github.com/KaPie2/spacebattle-core-engine/pull/55), SHA `f945af1`, есть проект `SpaceBattle.Server`, HTTP-вход `CommandEndpoint`, сборка `ServerApplication`, конфигурация и `GameServerRuntime`. Там реализованы связи Service → Registry → Router → Worker и кооперативная остановка. `HttpServerTests` проверяют сеть, реальные скоупы, перегрузку и завершение потоков.

Эти пути отсутствуют в Git-дереве текущей ветки. Верхние диаграммы описывают только её базу `b802466`. После объединения заменить пунктирные связи и дополнить реальные зависимости; не создавать второй серверный хост по старой карте. WebSocket остаётся следующим этапом.

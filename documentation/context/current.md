# Текущая передача контекста

## Аудит кода и паттерны вместо условного ветвления · refactor/audit-no-if · база `bd93236`

На новой ветке `refactor/audit-no-if`, созданной от `feature/gameplay-fixes` (`bd93236`), проведён аудит кода ядра ([SpaceBattle.Lib](../../SpaceBattle.Lib)), HTTP-сервера ([SpaceBattle.Server](../../SpaceBattle.Server)) и клиентского интерфейса ([monitor.js](../../SpaceBattle.Server/wwwroot/monitor.js)):

- **Сложное ветвление вынесено в полноценные паттерны ООП и доменные политики без искусственных обёрток (`Flow.cs`/`Guard`, `Dictionary<bool, ...>` и `when(...)` удалены)**:
  - **State**: `ITransactionState` с Memento/откатом в [TransactionManager.cs](../../SpaceBattle.Lib/Transactions/TransactionManager.cs), `IRouteState` в [WorkerTransfers.cs](../../SpaceBattle.Lib/Server/Runtime/WorkerTransfers.cs), `IGameModeState` в [GameModeState.cs](../../SpaceBattle.Server/Modes/GameModeState.cs).
  - **Strategy / Policy**: `IDispatchMode` в [GameWorker.cs](../../SpaceBattle.Lib/Threading/GameWorker.cs), выбор политик `IFuelMovePolicy`, `IMotionRulePolicy`, `ICollisionCheckPolicy` в [ConfiguredGameFactory.cs](../../SpaceBattle.Server/Composition/ConfiguredGameFactory.cs).
  - **Chain-of-Responsibility / таблицы правил**: `GameRulesDsl`, `GameRulePolicyCatalog`, `CommandRequestValidator`, `BotOpponentDriver.DecisionChain`, `ERROR_BANNER_RULES`, доменные словари `WS_HANDLERS`, `KEY_COMMANDS` и таблицы статусов в endpoint-слое; оставлены только базовые проверки контрактов и предусловий (`if` / `ThrowIfNull`).
- **Исправлены выявленные при аудите дефекты**:
  - В [Vector.cs](../../SpaceBattle.Lib/Geometry/Vector.cs) добавлены отсутствовавшие проверки на `null` в конструкторе `params int[]` и `operator +`.
  - В [CommandSubmission.cs](../../SpaceBattle.Lib/Server/Submission/CommandSubmission.cs) резерв канала результата освобождается при сбое `Track`.
  - В [ProxyResultStream.cs](../../SpaceBattle.Server/Migration/ProxyResultStream.cs) порядок перехвата исключений исправлен так, что `ChannelClosedException` обрабатывается до базового `InvalidOperationException`.
- **Проверки перед коммитом**:
  - `dotnet test SpaceBattle.sln --configuration Release --nologo --collect "XPlat Code Coverage"`: **594/594** тестов прошли, `0` провалено, `0` пропущено.
  - `py -3 scripts/check_coverage.py`: **PASSED** — `lines 5456/5644 (96.67%)`, `branches 2607/2812 (92.71%)`.
  - `dotnet format SpaceBattle.sln --no-restore --verify-no-changes`, `node --check SpaceBattle.Server/wwwroot/monitor.js`, `py -3 scripts/check_harness.py` и `git diff --check`: exit `0`.

## К7 · feature/gameplay-fixes · база `21919e5`

Закрыт пункт К7 ([ROADMAP](../../ROADMAP.md)) без использования `if` в подсистеме [CodeGeneration](../../SpaceBattle.Lib/CodeGeneration):

- В [AdapterCodeGenerator.cs](../../SpaceBattle.Lib/CodeGeneration/AdapterCodeGenerator.cs), [AdapterCompiler.cs](../../SpaceBattle.Lib/CodeGeneration/AdapterCompiler.cs), [AdapterRegistrationBuilder.cs](../../SpaceBattle.Lib/CodeGeneration/AdapterRegistrationBuilder.cs) и [AutoInjectedCommandFactory.cs](../../SpaceBattle.Lib/CodeGeneration/AutoInjectedCommandFactory.cs) все условные переходы заменены декларативными правилами-предикатами, словарями обработчиков, LINQ-цепочками и провайдерами шаблонов (в каталоге `SpaceBattle.Lib/CodeGeneration` `0` операторов `if`).
- Добавлен ограниченный кэш [AdapterRegistrationCache.cs](../../SpaceBattle.Lib/CodeGeneration/AdapterRegistrationCache.cs) (`DefaultMaxEntries = 256`) по ключу `(InterfaceType, AdapterSource, RegistrationSource)`: повторные регистрации при создании игр и переносах в разных scopes переиспользуют одну скомпилированную сборку без роста памяти, смена `Adapters.Template` компилирует отдельный вариант, а зависимости свойств по-прежнему разрешаются в активном IoC scope.
- Ранняя проверка сигнатур в `AdapterCodeGenerator` отклоняет методы, индексаторы, события, `init`-свойства и открытые generic-интерфейсы (`NotSupportedException`) и корректно форматирует массивы и закрытые generic-свойства.
- Расширены [RegisterAdapterCommandTests.cs](../../SpaceBattle.Lib.Tests/CodeGeneration/RegisterAdapterCommandTests.cs): полный прогон `Release` — **594/594** тестов прошли (`lines 5443/5630 (96.68%)`, `branches 2853/3067 (93.02%)`), `dotnet format --verify-no-changes` и `check_harness.py` прошли. Изменения в рабочей копии не закоммичены.

## К6 · feature/gameplay-fixes · база `889b8f2`

К5 отправлен в origin. По К6 адаптированы три файла из c9ee7d5 без слияния старой ветки. Сервер использует дискретную модель по ADR-032. [Проверки](../CURRENT_STATE.md) прошли. Далее К7 из [аудита](../p5/AUDIT.md). Начать с [регистрации адаптеров](../../SpaceBattle.Lib/CodeGeneration/AdapterRegistrationBuilder.cs) и тестов кэша в разных scopes.

## К5 · feature/gameplay-fixes · база `9312c6e`

К4 отправлен в origin. По К5 воспроизведён и исправлен отказ второй записи при движении Ship. [Проверки](../CURRENT_STATE.md) прошли. При отказе обратной записи действует ограничение из [контракта](../CONTRACTS.md). Далее К6 по [аудиту](../p5/AUDIT.md). Сравнить ЯД-09 с реализацией в origin/feature/collision-bitmask-lookup.

## К4 · feature/gameplay-fixes · база `fce692b`

Адаптирован цикл из `b1ee021` без слияния старой ветки. [Тесты](../../SpaceBattle.Lib.Tests/IoC/ContinuousActionTests.cs) охватывают очередь, изоляцию имён, остановку и отказы. К4 относится к IoC ядра с настроенным приёмником. Новых HTTP-маршрутов и переноса активного действия между процессами нет. [Проверки](../CURRENT_STATE.md) прошли. Далее К5 из [аудита](../p5/AUDIT.md). Сначала проверить отказ второй записи при commit и сравнить словарь, агрегат Ship и события.

## К2 · feature/gameplay-fixes · база `7ede4c7`

Для К2 обновлены [CI](../../.github/workflows/ci.yml), [проверка покрытия](../../scripts/check_coverage.py) и [тесты](../../scripts/tests/test_check_coverage.py). Устранены замечания WHITESPACE в трёх тестовых файлах. [Полная локальная проверка форматирования](../CURRENT_STATE.md) прошла. На PR в main проверить статус job и комментарий GitHub Actions. Далее К4 по [плану](../../ROADMAP.md).

## К1 · feature/gameplay-fixes · база `a5286c2`

Исправления D5.1 и D6.1 отправлены в origin. К1 закрыт локально. [GameScopeFactoryTests](../../SpaceBattle.Lib.Tests/Server/GameScopeFactoryTests.cs) проверяют изоляцию регистрации и возврат прежнего scope при успехе и исключении. Последняя отдельная проверка П5 перенесена в штатный набор, подключение через Probes.targets удалено. Код сервера и ядра не менялся. Далее К2 — единая проверка обоих показателей покрытия в CI. [Итоги запуска](../CURRENT_STATE.md).

## D5.1 и D6.1 · feature/gameplay-fixes · база `5ee2319`

После ревью исправлены единицы явного поворота и сохранение стартовых объектов при переносе между серверами. [Контракты](../CONTRACTS.md) описывают отказ при дробном числе делений и чтение старых пакетов. [Сценарии П5](../p5/AUDIT.md) и [результаты проверок](../CURRENT_STATE.md). Далее К2 и открытые пункты П5. Старые заметки с feature/access-roles сохранены отдельно в Git stash с названием «Local D5 plan and review notes on feature/access-roles».

## D6 · feature/gameplay-fixes · база `b46ff3e`

По ADR-030 сохранены режим, исход и стартовые параметры боя. При штатном завершении оставшиеся вне очереди шаги программы отменяются. Восстановление между запусками проверяется в [SessionRecoveryTests](../../SpaceBattle.Lib.Tests/Server/SessionRecoveryTests.cs). Запуск старых снимков без session сохраняет прежнее поведение. [Результаты](../CURRENT_STATE.md).

## D5 · feature/gameplay-fixes · база `e55513a`

Согласно ADR-029 направление нормализуется, знаковое приращение хранится отдельно. При повороте [корабль](../../SpaceBattle.Lib/GameObjects/Ship.cs) сохраняет модуль скорости. В снимке `speed` нужен только при потере точности проекции. [Тесты поворотов](../../SpaceBattle.Lib.Tests/Server/HeadingTests.cs) охватывают обе стороны, отключённую привязку к курсу и восстановление. [Результаты](../CURRENT_STATE.md).

## 02.01.2027 — повторный П5, feature/access-roles, поверх edd659d

Вместе с отчётом П5 добавлены исправления D1–D3. По [ADR-027](../../DECISIONS.md) смену боя выполняет владелец, программа резервирует места до приёма, ошибочный старт сохраняет прежний режим. [Регрессии](../../SpaceBattle.Lib.Tests/Server/SessionAdmissionTests.cs) входят в обычный запуск. [Результаты и ограничения](../CURRENT_STATE.md) включают замечания форматирования в трёх прежних файлах.

Исправлен также D4. Вместо P5Probe_CrossedShip в штатных [тестах боя](../../SpaceBattle.Lib.Tests/Server/CombatBoundaryTests.cs) проверяется каждый пройденный отрезок. Предрасчёт ЯД-09 остаётся отдельной задачей. Дополнительные требования преподавателя по ответу пользователя остаются открытыми.

## 02.01.2027 — аудит покрытия feature/access-roles, af8a664

Локальная ветка отслеживает origin/feature/access-roles. Поверх базы `af8a664` добавлены [тесты](../PROJECT_MAP.md) и подключены режимы в тестовом HTTP-хосте. Тестовой сборке открыт доступ к internal сервера. Для проверки [LaptopDemo](../../SpaceBattle.Server/Migration/LaptopDemo.cs) передаются потоки ввода и вывода, для проверки HTTP-ответов ProgramResponse стал internal.

Оба показателя выше 90% в Debug и Release. [Проверки и ограничения](../CURRENT_STATE.md) включают три старых файла с замечаниями форматирования. [CI](../../.github/workflows/ci.yml) не менялся, Ubuntu с SDK 9 не проверяли. Отдельная задача К2 — сравнивать оба счётчика Cobertura без округления и использовать единый результат для job и комментария.

На базе `49ef6b4` добавлены [роли монитора](../../README.md#роли-в-мониторе). Сервер проверяет код перед выполнением игрового POST, в том числе при проксировании. Роль действует на все игры сервера. [Тесты доступа](../../SpaceBattle.Lib.Tests/Server/MonitorAccessTests.cs) проверяют смену роли, итоговую позицию корабля и неверную конфигурацию.

На базе `b9f094b` добавлены проверка доступности получателя до паузы, сверка переноса по идентификатору и сохранение режима игры. После подтверждения [RemoteGameProxy](../../SpaceBattle.Server/Migration/RemoteGameProxy.cs) пересылает запросы с исходного адреса. Результаты поступают в прежний WebSocket. При потере подтверждения команда автоматически не повторяется.

[Сценарии переноса](../../SpaceBattle.Lib.Tests/Server/RemoteTransferProcessTests.cs) охватывают два процесса, двух клиентов, возврат игры и потерю связи. Протокол описан в [контрактах](../CONTRACTS.md).

В Release прошли 368 тестов, покрытие строк 90,06%. В отдельном профиле Edge проверены неверный код, вход игрока, смена роли на администратора, проверка правил и выход. Перенос проверен между локальными процессами.

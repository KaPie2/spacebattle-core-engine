# Текущая передача контекста

## 29.12.2026 — локальная проверка П4

После исправления отступов и переносов строк в трёх тестовых файлах проверка форматирования всего решения прошла.

На feature/game-visualization, 1d4cb7e, добавлен [тест LaptopDemo в xUnit](../../SpaceBattle.Lib.Tests/Server/RemoteTransferProcessTests.cs). Два процесса и два клиента прошли перенос и возврат по HTTPS. [Результаты](../CURRENT_STATE.md). При наличии второго компьютера повторить [демонстрацию](../../README.md) через физическую сеть. Проверка остановки B касается недоступной цели до переноса, аварийная смена владельца не предусмотрена.

## 29.12.2026 — прокси после переноса

В рабочем дереве feature/game-visualization поверх 06804dd реализовано продолжение игры через старый адрес и исходный WebSocket. Предыдущая запись описывает состояние до правок. См. [контракт](../CONTRACTS.md), [проверки](../CURRENT_STATE.md) и [демонстрацию](../../README.md). Локально A → B → A проверен. Далее повторить на двух ноутбуках. Для обратного переноса открыть монитор владельца. Сохраняются пауза 409 при экспорте и зависимость от работающего источника для его клиентов.

## 29.12.2026 — сверка трактовки горячего переноса

На `feature/game-visualization`, `06804dd`, сопоставлены конспект лекции 3 (§5), планы команды и [БТ-06, АР-09/11](../PROJECT_SPEC.md). Конспект описывает восстановление данных и очереди. [ADR-021 и ADR-025](../../DECISIONS.md) различают локальный буфер и сетевую паузу с завершением принятой работы. [Старый адрес](../CONTRACTS.md) не переносит WebSocket-канал. Дословная расшифровка и исходный ПЗ 3 не найдены. Требование непрерывно копировать бой или автоматически переключаться после аварии по этим материалам не подтверждено. Изменена только эта запись, поведение не менялось.

## Интеграция с 7efd107 от 26.12.2026

Сохранены ручная сверка через /monitor/resolve и диагностика подключения. При автоматической сверке после NotFound разрешён один повтор того же пакета. Release — 357 тестов прошли, подробности в [сводке](../CURRENT_STATE.md).

## Интеграция с 9d33ddd от 26.12.2026

Перенос совмещён с редактором правил и боем. При экспорте заблокированы старт и выход. Восстановление учитывает Health и MaxHealth. На чистой сборке Release прошли 356 тестов, включая перенос здоровья 45/120. Повторно проверены два локальных клиента, node --check и харнесс. См. [сводку](../CURRENT_STATE.md). Ниже сохранены результаты до интеграции.

## 26.12.2026 — исправление переноса в игровом мониторе

Ветка `feature/game-visualization`, база `a8a8721`. [Сервис](../../SpaceBattle.Server/Migration/ServerMigrationService.cs) проверяет связь до паузы. [Координатор](../../SpaceBattle.Lib/Server/Migration/RemoteMigrationCoordinator.cs) сообщает об ошибках и допускает повтор того же пакета при NotFound для монитора. [Интерфейс](../../SpaceBattle.Server/wwwroot/monitor.js) предлагает повторную сверку после сбоя. Режим и соперник сохраняются. Активная программа блокирует начало переноса.

В [README](../../README.md) добавлен запуск одного сервера для двух игроков по Wi-Fi. Проверены два локальных клиента с отдельными каналами результатов и вызовом sendCommand без randomUUID (exit 0). Для проверки на физических устройствах оба игрока открывают адрес хоста.

[Результаты и команды](../CURRENT_STATE.md) — 14 целевых и 355 полных тестов, сборка, формат изменённых файлов, node --check, git diff --check и python scripts/check_harness.py прошли. Формат всего решения и порог покрытия ветвей не пройдены. В браузере проверено продолжение игры после переноса. Исходная сетевая причина на физических устройствах неизвестна. Следующий шаг — повторить [демо](../../README.md) с обновлёнными обоими ноутбуками и свежими кодами.

## Диагностика до исправления

На `a8a8721` исследована блокировка команд после сообщения о сверке.

- [Координатор](../../SpaceBattle.Lib/Server/Migration/RemoteMigrationCoordinator.cs) возвращает Indeterminate без записи исключения. [Монитор](../../SpaceBattle.Server/wwwroot/monitor.js) завершает обработчик. Автоматического вызова reconcile нет. По АР-11 нельзя снимать паузу по тайм-ауту.
- Пройдено 10 целевых тестов (exit 0). При недоступной цели получен Indeterminate. Проверить пару LaptopDemo целиком не удалось, порт 5192 уже занимал рабочий B. Его не останавливали.
- Причина исходного сетевого сбоя неизвестна. Следующий шаг — проверить TCP 5443 между ноутбуками и добавить диагностику исключений с operationId без секретов, затем ограниченную сверку на источнике.

### Сверка с требованиями на том же SHA

По [БТ-06 и АР-11](../PROJECT_SPEC.md) и [ADR-025](../../DECISIONS.md) пауза до решения корректна, [контракт](../CONTRACTS.md) допускает ручную сверку. В UI нет пути завершить её. В [GameModeState.cs](../../SpaceBattle.Server/Modes/GameModeState.cs) программа получает Accepted до постановки всех шагов, StopGame отменяет остаток и сбрасывает режим даже при последующем отказе. Это вывод по коду, отдельного теста с активной программой не запускали. Проверить перенос из второго клиента между шагами и отказ цели.

## Обновление интерфейса и боя в 9d33ddd

На базе `a8a8721` в ветке `feature/game-visualization` добавлены настройка правил в UI перед началом игры, здоровье кораблей (`Health`/`MaxHealth`), стрельба (`Fire` / `Ship.Fire`), условия победы/поражения и кнопка выхода из игры (`POST /games/{id}/exit`).

На базе 9d33ddd монитор проверяет доступность получателя до паузы и предлагает сверку незавершённых операций. При сверке получатель подтверждает уже принятую игру либо закрывает операцию для запоздалого пакета. Вторая попытка запуска игры допустима только после подтверждения отказа. Прошли 16 целевых тестов и перенос двух кораблей A → B → A в отдельных локальных процессах. Для проверки на ноутбуках нужны запущенные процессы одной сессии.

## Запрос и результат

- **Здоровье, стрельба и правила до старта:** [Ship.cs](../../SpaceBattle.Lib/GameObjects/Ship.cs), [ShipSnapshot.cs](../../SpaceBattle.Lib/GameObjects/ShipSnapshot.cs), [ShipRulePolicies.cs](../../SpaceBattle.Lib/Commands/ShipRulePolicies.cs) (`FindBeamTarget`), [RegisterIoCDependencyShip.cs](../../SpaceBattle.Lib/IoC/RegisterIoCDependencyShip.cs) (`Ship.Fire` / `TransactionalFireCommand`), [GameRulesAndCommands.cs](../../SpaceBattle.Lib/Server/GameRulesAndCommands.cs), [ServerSnapshotContracts.cs](../../SpaceBattle.Lib/Server/Snapshots/ServerSnapshotContracts.cs), [ServerSnapshotBuilders.cs](../../SpaceBattle.Lib/Server/Snapshots/ServerSnapshotBuilders.cs), [GameServerOptions.cs](../../SpaceBattle.Server/Configuration/GameServerOptions.cs), [rules.txt](../../SpaceBattle.Server/rules.txt), [appsettings.json](../../SpaceBattle.Server/appsettings.json).
- **Режимы, завершение игры и эндпоинты:** [ConfiguredGameFactory.cs](../../SpaceBattle.Server/Composition/ConfiguredGameFactory.cs) (`ConfigureAndResetBeforeStart`, `OnGameFinished`, `GameShotDto`, `GameOutcomeDto`, `SetExitedOutcome`), [GameModeState.cs](../../SpaceBattle.Server/Modes/GameModeState.cs) (`FinishedGameModeState`, `StartGameRequestDto`, `StartGame`, `ExitGame`, `FinishGame`, стрельба в `BotOpponentDriver`), [GameModeEndpoints.cs](../../SpaceBattle.Server/Http/GameModeEndpoints.cs) (`POST /games/{id}/start`, `POST /games/{id}/exit`), [StateEndpoints.cs](../../SpaceBattle.Server/Http/StateEndpoints.cs), [Program.cs](../../SpaceBattle.Server/Program.cs), [RulesAndCommandsTests.cs](../../SpaceBattle.Lib.Tests/Server/RulesAndCommandsTests.cs).
- **UI:** [monitor.html](../../SpaceBattle.Server/wwwroot/monitor.html) и [monitor.js](../../SpaceBattle.Server/wwwroot/monitor.js) — редактор правил до начала игры в стартовом `<dialog>` (`burn_fuel`, `follow_heading`, `check_collisions`, `field_bounds`, `max_step`, `allowed_commands`, кнопка «По умолчанию»), кнопка «Выстрел» (`Fire`, клавиша `F`), лазерный луч и полоски здоровья кораблей в HUD и на SVG-поле, кнопка «Выйти», баннер исхода боя (`won` / `lost` / `exited`) и кнопка «Сыграть ещё раз».

## Проверки и продолжение

`dotnet format SpaceBattle.sln --no-restore --verify-no-changes` прошёл; `dotnet test SpaceBattle.sln --configuration Release --nologo` — **352 теста пройдено** (0 не пройдено, 0 пропущено); `py -3 scripts/check_harness.py` и live-проверка UI на `http://127.0.0.1:5097/monitor.html` (`1280×800` и `390×844`) выполнены; изменения в рабочей копии не закоммичены.

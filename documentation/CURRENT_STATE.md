# Проверенное состояние проекта

Дата: **10.12.2026**. База: **b8024663a2a9450724e28f413499e2c0eac28a11** (`origin/main`, PR №54 присутствует в истории). Рабочая ветка `feature_ioc` обновлена fast-forward с `c4828a0`; локальная `main` не менялась. Документация и скрипты харнесса подготовлены поверх этой базы. Это датированный снимок, не обещание состояния будущего HEAD.

## Проверки

| Команда | Наблюдаемый результат |
| --- | --- |
| dotnet format SpaceBattle.sln --verify-no-changes --no-restore --verbosity diagnostic | Exit 0, 0 файлов отформатировано |
| dotnet build SpaceBattle.sln --configuration Release | Exit 0; 8 предупреждений: CS9057 о версии анализаторов и CS8600/CS8625 в RotateCommandTests |
| dotnet test SpaceBattle.sln --configuration Release --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/harness-review/test-results | Exit 0; 149 passed, 0 failed, 0 skipped |
| Покрытие по счётчикам Cobertura | 730/764 строк = 95,55%; 288/328 ветвей = 87,80% |
| python scripts/check_harness.py | Exit 0: 21 Markdown-файл, 5 навыков и 2 SHA-256 исходных PDF |
| python -m unittest discover -s scripts/tests | Exit 0: 8 тестов скриптов, включая отказ при сломанной ссылке/источнике и границы порога |
| quick_validate.py из skill-creator для каждого skills/* | Все 5 навыков валидны; выполнено системным Python с -X utf8 (в bundled Python отсутствовал PyYAML) |
| check_coverage.py для XML этого запуска | Exit 1: реальный отказ по branch 87,80%, как требует контракт checker |

Локальный SDK 8.0.400, runtime 8.0.8; библиотека/тесты target net8.0. Build/test сначала завершились в песочнице с code 1 без полезной диагностики; приведённые успешные результаты получены повторным разрешённым запуском. Это не ошибка тестов. Исходный CI устанавливает SDK 9, не был запущен этим чатом.

Проценты выше вычислены из целых счётчиков. Атрибут line-rate в XML усечён до 0.9554; checker использует счётчики, а не округлённый атрибут.

**НФ-02 не закрыто:** branch ниже 90%; workflow только печатает сообщение о низком покрытии, не делает `exit 1`, проверяет лишь line и отбрасывает дробную часть. Новый локальный checker позволяет честно проверить оба порога; CI пока не изменён.

## Трассировка требований к реализации

Статусы: **есть** — поведение реализовано и есть целевые тесты; **частично** — указан предел доказательства; **нет в базе** — не найдено в данном SHA. Статус «есть» не означает принятие преподавателем.

| Требования | Статус и доказательство | Что не закрыто |
| --- | --- | --- |
| АР-01/02, ЯД-01/06 | Частично: [CodeGeneration tests](../SpaceBattle.Lib.Tests/CodeGeneration), [Integration](../SpaceBattle.Lib.Tests/Integration/GameThreadIntegrationTests.cs); TXT + Roslyn, фабрики и адаптеры работают | Сетевого расширения ещё нет; общий кэш компиляции/полный контракт неподдерживаемых сигнатур не подтверждены |
| АР-03/04, БТ-02 | Есть на уровне компонентов: [GameSchedulerTests](../SpaceBattle.Lib.Tests/Threading/GameSchedulerTests.cs), [GameWorkerTests](../SpaceBattle.Lib.Tests/Threading/GameWorkerTests.cs), [GameThreadLoadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadLoadTests.cs) | Полный хост и протокол передачи единственного владения не собраны |
| АР-05, БТ-03 | Частично: [router](../SpaceBattle.Lib.Tests/Threading/GameCommandRouterTests.cs) и worker проверяют QueueFull/возобновление | ScheduledGame.Queue не ограничена; общего лимита backlog нет |
| АР-06/07, БТ-01 | Частично: [CommandSubmissionTests](../SpaceBattle.Lib.Tests/Server/CommandSubmissionTests.cs), [GameScopeFactory](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs) | Нет HTTP/WebSocket, хоста, конкретных factory/registry и стыка с Route; generation только >=0; отсутствует канал результата |
| АР-07, ЯД-07 | Частично: [изоляция router](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyExceptionHandlerTests.cs), [маршруты](../SpaceBattle.Lib.Tests/ExceptionHandlerRouterTests.cs) | Нет прямых GameScopeFactoryTests. GameWorkerTests имитирует scope строковой переменной, не доказывает интеграцию реальных App.Scopes на квантах |
| АР-08, БТ-08 | Частично: [GameThreadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadTests.cs) проверяют следующую команду после обработанного сбоя | Нет supervisor, SoftStopCommand/HardStopCommand. StopImmediately только ставит флаг, не закрывает Receive и не очищает очередь. Ошибка реакции может завершить поток |
| АР-09, БТ-06 | Нет в базе | GameProxy/владение/поздняя доставка — работа из №52 по S1/S2; проверка и интеграция отдельно |
| АР-10, БТ-07 | Частично: [JsonServerSnapshotSerializerTests](../SpaceBattle.Lib.Tests/Server/JsonServerSnapshotSerializerTests.cs) — 2 теста DTO | Нет валидации версии/rehydration, pending commands и согласованной границы снимка |
| АР-11 | Нет в базе | Межпроцессный перенос, ID операции, подтверждения/тайм-ауты |
| АР-12, БТ-05 | Нет в базе | Агрегат/топливо/события — №53 по S1/S2; статус открытого PR онлайн не проверялся |
| ЯД-02 | Есть основа: [NVector](../SpaceBattle.Lib/Geometry/Vector.cs), [VectorTests](../SpaceBattle.Lib.Tests/Geometry/VectorTests.cs) | Полноту крайних случаев проверять по конкретному изменению |
| ЯД-03 | Частично: [Angle](../SpaceBattle.Lib/Geometry/Angle.cs), [AngleTests](../SpaceBattle.Lib.Tests/Geometry/AngleTests.cs) | GetHashCode не реализован; отсутствуют Sin/Cos и стабильная speed/angle модель; недостаточна валидация входа |
| ЯД-04/08 | Macro есть: [MacroCommandTests](../SpaceBattle.Lib.Tests/Commands/MacroCommandTests.cs) | TransactionManager/rollback в базе нет; прежняя запись «внедрён» была неверна |
| ЯД-05 | Есть индирекция: [ActionsStopTests](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyActionsStopTests.cs) | Actions.Start отправляет одну команду; реестр и автоматическое продолжение длительных действий не реализованы |
| ЯД-09 | Частично: [Collisions tests](../SpaceBattle.Lib.Tests/Collisions) — сетка и аналитическая близость 2D траекторий | Нет offline bit lookup по форме/углу. Broad phase зависит от клеток и кандидатов; постоянное время всего конвейера не доказано |

## Следующие стыки, на которых легко ошибиться

1. `ICommandReceiver.Receive:void` и `GameCommandRouter.Route:CommandRoutingResult` пока не связаны. Не терять QueueFull при адаптации.
2. Фабрика команды сейчас вызывается из Submit. До сети решить, как исключить случайный scope запроса и передачу изменяемого состояния чужому потоку.
3. Квант ограничивает время между командами; медленная Execute может задержать worker. Это не real-time tick и не preemption.
4. Fallback требует зарегистрированный Logger.Log; общий retry-маршрут по ICommand способен повторять даже RepeatedCommand. Тестировать полную цепочку, не только тип обёртки.
5. Слияние PR №54 подтверждено локальной Git-историей. Статусы №52/53/44 — сведения документов, а не актуальная проверка GitHub. Не объявлять чужую ветку готовой/сломавшейся без её просмотра.

Задачи и порядок интеграции — [ROADMAP.md](../ROADMAP.md). После изменения кода обновлять только затронутые строки этой сводки с новым SHA/датой/командой; старые результаты не переносить как свежие.

# Состояние проекта и границы проверки

Дата: 10.12.2026. База C#-кода этой ветки: **b8024663a2a9450724e28f413499e2c0eac28a11**, после слияния №54. База харнесса: **9a698c4**, ветка `feature_ioc`. Ниже сохранён исторический снимок; актуализация объединённого дерева приведена в конце.

## Проверки и их происхождение

Предыдущая редакция харнесса сообщала о 149 успешных тестах, line 95,55% и branch 87,80%. Это исторический отчёт автора документа; в текущей задаче эти результаты не воспроизводились. Исходный отчёт покрытия в Git не хранится.

Указанные прежде проверки вложений и coverage-скрипта нельзя повторить из исходного коммита харнесса: соответствующие файлы не были добавлены в Git. Зависимость от них удалена. Текущая проверка документов самостоятельна; команды и результаты находятся в [передаче контекста](context/current.md).

Целевое правило команды НФ-02 — line и branch строго >90%. В workflow этой базы проверка печатает сообщение, но не завершает job ошибкой при низком покрытии и не проверяет branch. Исправление gate остаётся задачей К2; проверка Markdown его не заменяет.

## HTTP-сервер: исходная проверка серверной ветки

[PR №55](https://github.com/KaPie2/spacebattle-core-engine/pull/55), `feature/server-endpoints`, проверенная версия `f945af1`: запускаемый хост, POST /commands, связь Submit с router, ограничение принятого остатка и корректное завершение потоков. Проверки ранее в этой работе: 163 успешных теста, включая 14 HTTP-тестов; format и Release build успешны; ручной запрос получил 202 и привёл к исполнению Move; CI прошёл. Это результаты серверной ветки, не новый запуск на `feature_ioc`.

В №55 ещё нет WebSocket и сетевого сообщения об итоге исполнения. Снимки DTO не равны восстановлению игры. Перенос №52 и агрегат №53 рассматриваются отдельно.

## Историческая трассировка базы b802466 (до интеграции HTTP)

Статусы: **есть** — поведение реализовано и есть целевые тесты; **частично** — указан предел доказательства; **нет в базе** — не найдено в данном SHA. Статус «есть» не означает принятие преподавателем.

| Требования | Статус и доказательство | Что не закрыто |
| --- | --- | --- |
| АР-01/02, ЯД-01/06 | Частично: [CodeGeneration tests](../SpaceBattle.Lib.Tests/CodeGeneration), [Integration](../SpaceBattle.Lib.Tests/Integration/GameThreadIntegrationTests.cs); TXT + Roslyn, фабрики и адаптеры работают | Сетевого расширения ещё нет; общий кэш компиляции/полный контракт неподдерживаемых сигнатур не подтверждены |
| АР-03/04, БТ-02 | Есть на уровне компонентов: [GameSchedulerTests](../SpaceBattle.Lib.Tests/Threading/GameSchedulerTests.cs), [GameWorkerTests](../SpaceBattle.Lib.Tests/Threading/GameWorkerTests.cs), [GameThreadLoadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadLoadTests.cs) | Полный хост и протокол передачи единственного владения не собраны |
| АР-05, БТ-03 | Частично: [router](../SpaceBattle.Lib.Tests/Threading/GameCommandRouterTests.cs) и worker проверяют QueueFull/возобновление | ScheduledGame.Queue не ограничена; общего лимита backlog нет |
| АР-06/07, БТ-01 | Частично: [CommandSubmissionTests](../SpaceBattle.Lib.Tests/Server/CommandSubmissionTests.cs), [GameScopeFactory](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs) | Нет HTTP/WebSocket, хоста, конкретных factory/registry и стыка с Route; generation только >=0; отсутствует канал результата |
| АР-07, ЯД-07 | Частично: [изоляция router](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyExceptionHandlerTests.cs), [маршруты](../SpaceBattle.Lib.Tests/ExceptionHandlerRouterTests.cs) | Нет прямых GameScopeFactoryTests. GameWorkerTests имитирует scope строковой переменной, не доказывает интеграцию реальных App.Scopes на квантах |
| АР-08, БТ-08 | Частично: [GameThreadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadTests.cs) проверяют следующую команду после обработанного сбоя | Нет supervisor, SoftStopCommand/HardStopCommand. StopImmediately только ставит флаг, не закрывает Receive и не очищает очередь. Ошибка реакции может завершить поток |
| АР-09, БТ-06 | Нет в базе | GameProxy/владение/поздняя доставка — работа из №52 в отдельной ветке; проверка и интеграция отдельно |
| АР-10, БТ-07 | Частично: [JsonServerSnapshotSerializerTests](../SpaceBattle.Lib.Tests/Server/JsonServerSnapshotSerializerTests.cs) — 2 теста DTO | Нет валидации версии/rehydration, pending commands и согласованной границы снимка |
| АР-11 | Нет в базе | Межпроцессный перенос, ID операции, подтверждения/тайм-ауты |
| АР-12, БТ-05 | Нет в базе | Агрегат/топливо/события — №53 в отдельной ветке; статус открытого PR онлайн не проверялся |
| ЯД-02 | Есть основа: [NVector](../SpaceBattle.Lib/Geometry/Vector.cs), [VectorTests](../SpaceBattle.Lib.Tests/Geometry/VectorTests.cs) | Полноту крайних случаев проверять по конкретному изменению |
| ЯД-03 | Частично: [Angle](../SpaceBattle.Lib/Geometry/Angle.cs), [AngleTests](../SpaceBattle.Lib.Tests/Geometry/AngleTests.cs) | GetHashCode не реализован; отсутствуют Sin/Cos и стабильная speed/angle модель; недостаточна валидация входа |
| ЯД-04/08 | Macro есть: [MacroCommandTests](../SpaceBattle.Lib.Tests/Commands/MacroCommandTests.cs) | TransactionManager/rollback в базе нет; прежняя запись «внедрён» была неверна |
| ЯД-05 | Есть индирекция: [ActionsStopTests](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyActionsStopTests.cs) | Actions.Start отправляет одну команду; реестр и автоматическое продолжение длительных действий не реализованы |
| ЯД-09 | Частично: [Collisions tests](../SpaceBattle.Lib.Tests/Collisions) — сетка и аналитическая близость 2D траекторий | Нет offline bit lookup по форме/углу. Broad phase зависит от клеток и кандидатов; постоянное время всего конвейера не доказано |

## Следующие стыки

1. При интеграции №55 сохранить передачу отказов router и ограничение всего принятого остатка.
2. Создавать игровые зависимости в scope игры, а не в случайном scope HTTP-потока.
3. Квант ограничивает время между командами; медленная Execute может задержать worker.
4. Для WebSocket определить назначение канала, корреляцию результата и поведение при отключении.
5. Перед пересмотром №52 и проверкой №53 сверить их актуальный код и состояние GitHub. Рабочий план не доказывает готовность этих PR.

Порядок интеграции — [ROADMAP.md](../ROADMAP.md). Старые результаты не переносить как свежие после изменения кода.

## Проверка объединённого рабочего дерева 11.12.2026

База харнесса `c939bf9` плюс `feature/server-endpoints` `f945af1`. Слияние подготовлено без коммита в `feature_ioc`.

- HTTP-хост, конкретная фабрика, registry/router, проверка generation, полный лимит backlog воркера и кооперативный shutdown теперь присутствуют в рабочем дереве. Навигация — [PROJECT_MAP](PROJECT_MAP.md), запуск — [README](../README.md), контракт — [CONTRACTS](CONTRACTS.md).
- Целевые HttpServerTests: 14/14; полный Release-прогон: 163/163, без пропусков. Все команды завершились с exit 0.
- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore`: exit 0.
- `dotnet build SpaceBattle.sln --configuration Release --no-restore`: exit 0. Инкрементальная сборка без предупреждений; при первоначальной сборке тестов были CS9057 и прежние nullable-предупреждения RotateCommandTests.
- `dotnet test SpaceBattle.sln --configuration Release --no-build --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/merge-check`: exit 0. Покрытие: 960/992 строк (96,77%), 383/436 ветвей (87,84%). НФ-02 не выполнено по branch. Временный отчёт удалён после фиксации результата.
- Харнесс: 21 Markdown-файл, 5 навыков, 0 ошибок; unittest: 7/7. C#-код при разрешении конфликтов не редактировался.
- WebSocket, канал результата, агрегат, перенос, восстановление и supervisor этим слиянием не добавлены. Историческая таблица выше не описывает текущую готовность HTTP.

## М2б/М3б: HTTP + WebSocket, 11.12.2026

База `43b553eb5a396ccae111f5e821468ebfb6a97231`, ветка `feature_ioc`, незакоммиченные изменения. Пользователь согласовал комбинированный транспорт и поручил реализацию. Позднее уточнил: тесты самостоятельно запустит в VS Code; после этого агент тесты не запускал.

- В код добавлены GET /ws/results, subprotocol spacebattle.results.v1, ready и commandResult. POST /commands использует прежний общий сервис и необязательный resultChannelId; без него сохранён HTTP-режим.
- CommandResultTracking исполняет исходную команду и реакцию в game scope; отдельно сообщает execution_failed/error_handler_failed. Ошибка реакции не входит повторно во внешний error/retry-маршрут. ICommand и scheduler не изменены.
- Резерв канала охватывает ожидающее исполнение, очередь результатов и текущую отправку; место выделяется до приёма runtime, освобождается при отказе. Сетевой отправитель работает отдельно от воркера. Закрытие удаляет канал из маршрутизации и освобождает буфер; принятые игровые команды продолжают выполняться.
- Настроены лимиты соединений/результатов и тайм-ауты upgrade/send/shutdown. Остановка запускается из ApplicationStopping, завершается после runtime drain и завершения сетевых задач.
- Добавлены сквозные WebSocketServerTests (partial HttpServerTests), CommandResultTests и [демо-клиент](../SpaceBattle.Server/requests/results-demo.ps1). Сценарии: две игры, ошибки/реакции, отказы, ограничение результатов, отключение/reconnect, остановка, медленная отправка и гонка закрытия/резервирования. Эти сценарии пока не подтверждены выполнением.

| Проверка | Результат |
| --- | --- |
| `dotnet format SpaceBattle.sln --verify-no-changes --no-restore --verbosity minimal` | Exit 0 после исправления форматирования новых тестов |
| `dotnet build SpaceBattle.sln --configuration Release --no-restore -m:1 -p:UseSharedCompilation=false --verbosity quiet` | Exit 0, включая компиляцию тестов. CS9057 из существующих пакетов; при пересборке тестов также прежние nullable-предупреждения RotateCommandTests |
| Целевой `dotnet test` с фильтром HttpServerTests | До уточнения пользователя runner не дошёл до вывода результатов; запуск остановлен (exit 1). Повтор одного WS-сценария с --no-build/--blame-hang-timeout также остановлен. Pass/fail тестов не получены |
| Запуск целевых тестов вне песочницы | Не выполнен: запрос разрешения отклонён. Затем пользователь оставил запуск тестов за собой |
| Полный test и XPlat coverage | Не запускались после уточнения пользователя. Новое покрытие неизвестно; зелёный quality gate не заявляется |
| Статический разбор results-demo.ps1 через PowerShell Parser.ParseFile | Exit 0, синтаксических ошибок нет; сетевое демо не запускалось |
| `python -B scripts/check_harness.py`; `git diff --check` | Exit 0; 21 Markdown-файл, 5 навыков, 0 ошибок ссылок/структуры |

Границы v1: best-effort без replay/дедупликации, без payload состояния, без авторизации игроков. Отложенный retry, восстановление, перенос и supervision не реализованы этой задачей. М3б ожидает фактического запуска тестов и демо; наличие кода не доказывает готовность поведения.

## Интеграция восстановления и supervisor, 11.12.2026

Ветка feature/server-recovery объединяет базу 68e3a70 с server_integration 334e9dc и подключает ServerRecoveryBootstrap и WorkerSupervisor к запускаемому хосту. Ранее описанные отсутствующие связи снимка/supervisor с HTTP закрыты этой интеграцией; межпроцессный перенос и №52 сюда не входят.

- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore --verbosity quiet`: exit 0.
- `dotnet build SpaceBattle.sln --configuration Release --no-restore --verbosity quiet`: exit 0, четыре прежних nullable-предупреждения в RotateCommandTests.
- Целевые HTTP/snapshot/supervisor тесты: 35 passed после исправления повторной регистрации Game.Object.
- `dotnet test SpaceBattle.sln --configuration Release --no-build --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/recovery-tests --verbosity minimal`: exit 0, 194 passed, 0 failed/skipped.
- Покрытие отчёта 4f2b9022-4184-4def-90f0-1af117866034: строки 1698/1747 = 97,20%; ветви 706/800 = 88,25%. НФ-02 НЕ закрыто: branch ниже целевого >90%. Проверки не изменяют CI gate.
- Реальные HTTP-тесты подтверждают сохранение после drain, загрузку JSON, продолжение Move, исполнение pending и запрет запуска с неверной версией. Тест аварии использует настоящий поток и сломанный обработчик: новый поток исполняет остаток, аварийная команда не повторяется, shutdown дожидается завершения.
- Отдельный ручной запуск Program/CLI в этой задаче не выполнялся. HTTP-тесты используют те же bootstrap/runtime/host и реальный Kestrel.
- Пределы: нет отката частичного эффекта аварийной команды, замены живого зависшего потока, журнала для восстановления после потери процесса и восстановления WS-соединений. Снимок снимается после штатного drain, не на работающем сервере.

## Завершение сетевого переноса, 12.12.2026

В feature/remote-game-transfer объединены de76e1c и серверная база 91c8055. Реализованы HTTP-транспорт, пауза/drain одной игры, динамическое подключение к воркеру, перенаправление старого адреса, терминальная сверка неопределённой операции и закрытие admission при остановке. Ограничения — ADR-019 и README.

Итоговые проверки:

- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore --verbosity quiet`: exit 0.
- Release build успешен; четыре прежних nullable-предупреждения RotateCommandTests.
- `dotnet test SpaceBattle.sln --configuration Release --collect "XPlat Code Coverage" --results-directory artifacts/remote-transfer-complete --verbosity quiet`: exit 0, 203 passed, 0 failed/skipped.
- RemoteTransferProcessTests запускает два отдельных dotnet-процесса и использует настоящий HTTP. Подтверждены перенос состояния, поздняя пересылка, идемпотентность, конфликт ID, tombstone и изоляция недоступной игры от остальных.
- `python -B scripts/check_harness.py`: 21 Markdown-файл, 5 навыков, 0 ошибок. `git diff --check`: exit 0.
- Покрытие отчёта bb05ff49-7367-499f-97f6-7b5ec0557ce1: 1890/2158 строк (87,58%), 788/1019 ветвей (77,33%). Целевые >90% НЕ достигнуты. Не выдавать успешные тесты за зелёный coverage gate; результаты отдельных процессов не представлены здесь как агрегированное покрытие всех процессов.

Первый полный прогон нашёл устаревшее ожидание для null-полей снимка после разрешения пустого списка игр. Тест приведён к fail-fast контракту; финальная версия прошла повторный полный прогон. Интеграция сохраняется локально, без нового push. PR №57 должен получить обновлённое описание зависимости от №58 при публикации.

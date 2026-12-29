# Состояние проекта и границы проверки

## 29.12.2026 — П4, проверка LaptopDemo на базе 1d4cb7e

После основного прогона исправлено форматирование ShipServerIntegrationTests, WorkerBalancingTests и WorkerTransferTests. Повторный запуск `dotnet format SpaceBattle.sln --no-restore --verify-no-changes` — 0.

- `dotnet test SpaceBattle.Lib.Tests -c Release --no-restore -m:1 --filter "FullyQualifiedName~LaptopDemo_HttpsRoundTrip"` — 0, 1/1. На одном компьютере два процесса с HTTPS и два клиента с исходными WebSocket прошли A → B → A. После переноса и возврата проверены один локальный владелец, поколение, ручной режим, позиции и топливо на обоих адресах. После остановки B новая попытка переноса с A вернула 502 до паузы, следующий ход на A дал [12,0].
- `dotnet build SpaceBattle.sln -c Release --no-restore -m:1` — 0. `dotnet test SpaceBattle.sln -c Release --no-build -m:1 --collect "XPlat Code Coverage" --results-directory artifacts/test-results` — 0, 361/361. Покрытие строк 90,35%, ветвей 77,01%. `dotnet format SpaceBattle.sln --no-restore --verify-no-changes` — 2, те же три файла, что в записи ниже. Серверный код не менялся. Реальная сеть между ноутбуками остаётся непроверенной.

## 29.12.2026 — прокси монитора поверх 06804dd

В рабочем дереве feature/game-visualization проверены два локальных процесса с HTTPS между ними. В браузере A → B → A с ручным Move через оставшуюся вкладку после каждого переноса дал [3,0], [6,0], [9,0] и 97 топлива. Две физические машины, VPS и аварийная смена владельца не проверялись.

- Целевые dotnet test в Release по RemoteTransferProcessTests, ServerExport, WorkerTransfer, RemoteMigrationContractTests, WebSocket и TransferRecovery — 63/63. Проверены также два канала, программа, переполнение, ошибка исполнения, потеря ответа и отсутствие повтора.
- `dotnet build SpaceBattle.sln -c Release -m:1 --no-restore` — 0. `dotnet test SpaceBattle.sln -c Release --no-build -m:1 --collect "XPlat Code Coverage" --results-directory artifacts/test-results` — 0, 360/360. Cobertura — 4233/4685 строк (90,35%), 1846/2397 ветвей (77,01%). Порог по ветвям не достигнут.
- `node --check SpaceBattle.Server/wwwroot/monitor.js` — 0. `dotnet format SpaceBattle.sln --no-restore --verify-no-changes` — 2 из-за прежнего форматирования ShipServerIntegrationTests, WorkerBalancingTests и WorkerTransferTests. С --include по изменённым и новым файлам C# — 0.

## 26.12.2026 — итоговая проверка поверх 7efd107

`dotnet test SpaceBattle.sln -c Release -m:1 --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/test-results` — exit 0, 357/357. Строки 90,98%, ветви 79,23%. Порог по ветвям не достигнут.

## 26.12.2026 — перенос поверх 9d33ddd

Первый прогон выявил сброс здоровья до 100. После переноса Health и MaxHealth в FromState и чистой сборки тест встречной миграции подтвердил 45/120. `dotnet build SpaceBattle.sln -c Release -m:1 --no-restore --no-incremental` и `dotnet test SpaceBattle.sln -c Release -m:1 --no-build --collect "XPlat Code Coverage" --results-directory artifacts/test-results` — exit 0, 356/356. Строки 91,36%, ветви 79,33%, порог ветвей не пройден.

## 26.12.2026 — исправление монитора поверх a8a8721

- Один сервер Release и два локальных клиента Node.js с разными WebSocket-каналами. Вызов sendCommand из monitor.js без crypto.randomUUID вернул два результата succeeded, координаты ship-1 и ship-2 стали [3,0] и [9,8]. Проверка `node --check SpaceBattle.Server/wwwroot/monitor.js` прошла.

- `dotnet test SpaceBattle.Lib.Tests -c Release --no-restore -m:1 --filter "FullyQualifiedName~RemoteTransferProcessTests|FullyQualifiedName~ServerExportTests|FullyQualifiedName~RemoteMigrationContractTests"` — 14/14 после сохранения прежнего формата пакета для realtime/manual. Первый прогон с явным полем режима не прошёл проверку дубликата.
- `dotnet build SpaceBattle.sln -c Release --no-restore -m:1` и `dotnet test SpaceBattle.sln -c Release --no-build -m:1 --collect "XPlat Code Coverage" --results-directory artifacts/test-results` — exit 0, 355/355, строки 91,33%, ветви 80,68%. Порог по ветвям не достигнут.
- `dotnet format SpaceBattle.sln --no-restore --verify-no-changes` — exit 2, пробелы в неизменённых ShipServerIntegrationTests.cs, WorkerBalancingTests.cs и WorkerTransferTests.cs. С ограничением `--include` на изменённые C# файлы — exit 0.
- Браузер, два локальных HTTP-процесса с appsettings.json и rules.txt. «Лететь» на A, «Перенести игру», позиция [3,0] на B, «Лететь» на B → [6,0]. Отдельно запрос во время программы из четырёх движений дал 409, после программы перенос завершился с [12,0] и топливом 96.
- LaptopDemo на двух loopback-адресах, HTTPS 5443, временные порты мониторов 15191/15192 из-за занятого 5192. Обмен кодами, A → B → A, бот выполнил ход на B. В исходниках возвращены штатные 5191/5192. Два физических ноутбука не проверены.

## 26.12.2026 — проверка переноса на a8a8721

`dotnet test SpaceBattle.Lib.Tests -c Release --no-restore -m:1 --filter "FullyQualifiedName~RemoteTransferProcessTests|FullyQualifiedName~ServerExportTests|FullyQualifiedName~RemoteMigrationContractTests"` — 10 из 10, exit 0. Повтор с `--no-build` также успешен. Проверены локальный HTTP-перенос и потеря подтверждения с явной сверкой. В отдельном запуске LaptopDemo при недоступном получателе монитор получил HTTP 200 с Indeterminate и пустой причиной. Связь между двумя ноутбуками по HTTPS не проверена.

## Историческая сводка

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

## Executor pool на базе main, 12.12.2026

feature/game-executor-pool пересоздана от origin/main fa5dccbc72793e737df40847bd0ea8556ff52959 по прямому уточнению пользователя. Изменения незакоммичены. PR №57/58 не включены, код recovery/переноса не переносился. Предыдущие результаты для b61c232 не относятся к этой базе.

- Целевые GameExecutorTests/GameSchedulerTests/HttpServerTests: exit 0, 37 passed; после проверки добавлен сценарий ошибки на возврате последнего кванта, он входит в полный итоговый прогон.
- `dotnet test SpaceBattle.sln --configuration Release --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/executor-pool-main-final`: exit 0, 191 passed, 0 failed/skipped. HTTP/WebSocket проходят на одном и нескольких executor-ах.
- Покрытие отчёта 38a67d59-84fb-4d31-bd5e-fbdd1c6503c9: 1282/1321 строк (97,05%), 532/600 ветвей (88,67%). Порог branch >90% НЕ достигнут, НФ-02 не закрыто.
- `dotnet build SpaceBattle.sln --configuration Release --no-restore`: exit 0. Итоговая инкрементальная сборка без предупреждений; первичная компиляция показала прежние четыре nullable-предупреждения RotateCommandTests.
- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore`: exit 0.
- `python -B scripts/check_harness.py` и `git diff --check`: exit 0.
- `git rev-list --count origin/main..HEAD`: 0. Отслеживание origin/main у feature-ветки снято; коммит, push и merge не выполнялись.

На этой базе нет supervisor. Фатальный сбой прекращает выдачу квантов и приём; остановка join-ит всех старых исполнителей и явно сообщает ошибку, а не успешное выполнение остатка. Автоматическое восстановление не обещается. После отдельного слияния №58 потребуется совместить supervisor с отзывом всех executor-ов; межсерверный capture из №57 должен дождаться возврата кванта. Связанные изменения старой базы сохранены в локальном резерве.

## П1. Перенос между воркерами, 24.12.2026

Локальная ветка feature/game-lifecycle поверх main 27a1ca2. Результаты для незакоммиченных изменений ADR-021. Прежняя реализация №52 не вливалась. После интеграции №59 и №44 сервер использует отдельные потоки исполнения и общий лимит на воркер.

- Целевой прогон WorkerTransferTests, HttpServerTests, GameWorkerTests, GameSchedulerTests и GameExecutorTests — 55 passed. После расширения сценариев фильтр Transfer/WorkerControl/HttpOnlyHost — 18 passed. Оба exit 0.
- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore` и `dotnet build SpaceBattle.sln --configuration Release --no-restore` — exit 0.
- `dotnet test SpaceBattle.sln -c Release --no-build --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/game-lifecycle-final` — exit 0, 247 passed, 0 failed/skipped. Отчёт d28f9f03-a7f0-449e-9f8a-412a2925311b — 1601/1642 строк (97,50%), 642/711 ветвей (90,30%). Оба значения строго выше 90% в этом локальном прогоне.
- Проверены 255 команд до и после начала передачи, квоты, встречные переносы и возврат, переполнение цели, зависимость от завершения кванта, фатальная ошибка и остановка. Kestrel-тест показывает Move → перенос → Move с одним WS-каналом и позицией [2,4]. Операторские маршруты проверены также на хосте без WS.
- Этот прогон относится к ручному переносу до подключения балансировки.

## П1. Автоматическая балансировка, 24.12.2026

Локальная ветка feature/game-lifecycle поверх 27a1ca2, рабочее дерево с ADR-021 и ADR-022. Результаты до коммита.

- Целевой фильтр Balanc, WorkerTransfer, HttpServerTests, GameWorkerTests, GameSchedulerTests и GameExecutorTests — 66 успешно, exit 0.
- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore` и `dotnet build SpaceBattle.sln -c Release --no-restore` — exit 0, сборка без предупреждений.
- `dotnet test SpaceBattle.sln -c Release --no-build --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/game-balance-final` — exit 0, 254 успешно, ошибок и пропусков нет. Отчёт 7cca2df6-e850-458a-8204-32dec174c653, покрыто 1685/1728 строк (97,51%) и 714/787 ветвей (90,72% по Cobertura).
- Тест с Kestrel подтвердил автоматический перенос game-3 при занятом исполнителе game-1 без ручного HTTP-запроса. Отдельно проверены смена ожидающей игры, пауза, краткий всплеск, смена владельца, исчерпание квоты после замера и остановка. В конфигурации с двумя исполнителями остаток из двух команд дошёл до цели после освобождения квоты.
- Проверка CI и длительный нагрузочный прогон не проводились. Восстановление после сбоя и передача между процессами остаются отдельными задачами.

## П1. Ревью перед публикацией, 24.12.2026

Ветка feature/game-lifecycle от 27a1ca2. Для АР-05 добавлен отдельный лимит поздних команд одной игры. HTTP-тест при лимите 1 и общей квоте 3 проверяет отказ 429, доступность оставшейся квоты другой игре и исполнение принятых команд.

- Целевой фильтр предыдущего прогона — 67 успешно. Проверка формата и сборка Release без restore завершились с exit 0.
- `dotnet test SpaceBattle.sln -c Release --no-build --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/game-lifecycle-review` — exit 0, 255 успешно без пропусков. Отчёт 98e4942d-57bf-4871-8341-2d5f14cac3e0, покрыто 1692/1736 строк и 719/791 ветвей. Оба показателя строго выше 90%.
- В отдельном процессе на localhost получен Transferred. GET /internal/workers подтвердил смену владельца game-1 с worker-1 на worker-2. Журнал двух Move показал позиции [1,2] и [2,4]. Сервер остановлен через Ctrl+C. Длительный нагрузочный прогон не проводился.

## П1. Фазы воркера и сервера, 24.12.2026

Локальная ветка feature/game-lifecycle поверх 5432605. После исправления форматирования 68 целевых тестов прошли, проверка формата и сборка Release без restore завершились с exit 0.

`dotnet test SpaceBattle.sln -c Release --no-build --no-restore --collect "XPlat Code Coverage" --results-directory artifacts/worker-state` — exit 0, 260 успешно без пропусков. Отчёт 6b37d1b0-c827-48f6-99d0-66fe1bb656c0, покрыто 1743/1791 строк и 723/795 ветвей. Проверены остановка до запуска, параллельные вызовы StopAsync, отказ повторного запуска после сбоя, фатальная ошибка при живом исполнителе и при передаче игры. Замена воркера и снимок v2 в этом прогоне не участвовали.

## 25.12.2026 · feature/server-resilience на 27a1ca2

Незакоммиченные изменения. .NET SDK 8.0.400. Целевые 53/53, format verify и Release build с --no-restore прошли. При перекомпиляции есть CS9057 из-за версии анализаторов. Полный XPlat Release — 252 passed, 0 failed, 0 skipped. В coverage.cobertura.xml запуска aa415183-8522-4ad3-b0c8-3e71bc41169e указаны line-rate 0.9762 (2057/2107) и branch-rate 0.9099 (839/922). Это локальный результат.

На локальном сервере в браузере /monitor.html показал для game-1 HTTP 202 и успешный WS-результат с одним commandId, затем [1,2] вместо [0,0]. Топливо осталось 100. Тест восстановления отдельно меняет запас с 42 до 39 внутри игрового scope, проверяет сохранённые поля и следующий Move до [2,4]. При аварии проверено ожидание второго активного исполнителя. Интеграция с переносом №60 и агрегатом №53 не проверялась.

## 25.12.2026 · совместная проверка задач 1–3

Общая сборка integration/final-demo объединяет локальные изменения №53, №60 и №61. Тесты TransferRecovery проверяют продолжение движения с топливом 100 → 90 → 80, поворот 1/8 → 3/8 → 5/8 и владельца worker-2 после перезапуска. Проверены сбои прежнего и нового владельца после переноса, а также обе стороны во время передачи с двумя поздними командами.

- dotnet test SpaceBattle.sln -c Release --no-restore --filter FullyQualifiedName~TransferRecovery — 5/5.
- После исправления форматирования теста ShipServerIntegrationTests команды dotnet format SpaceBattle.sln --no-restore --verify-no-changes и dotnet build SpaceBattle.sln -c Release --no-restore вернули 0. Предупреждений сборки нет.
- dotnet test SpaceBattle.sln -c Release --no-build --collect "XPlat Code Coverage" --results-directory artifacts/final-demo/coverage — 320/320 на 3b43dfe, пропущено 0. Покрыто 2730/2793 строк и 1142/1239 ветвей. Отчёт локальный.
- python -B scripts/check_harness.py и git diff --check прошли. Сетевой перенос между процессами и интерфейс двух серверов не проверялись.

## 25.12.2026 · П4 в feature/server-migration

Рабочее дерево поверх f89e0c7 (PR №62). Проверен встречный и обратный перенос между процессами, потеря ACK с повторной сверкой, продолжение Move и Rotate, пересылка по старому адресу, пауза при недоступном узле и восстановление принятой игры после замены воркера и штатной перезагрузки.

- `dotnet test SpaceBattle.sln -c Release --no-restore --filter "FullyQualifiedName~Remote|FullyQualifiedName~ServerExport" -m:1 -p:UseSharedCompilation=false` — код 0, 25/25.
- `dotnet format SpaceBattle.sln --verify-no-changes --no-restore` — код 2. Замечания WHITESPACE в неизменённых WorkerBalancingTests.cs (53) и WorkerTransferTests.cs (108–109). С --include для изменённых и новых C# файлов код 0.
- `dotnet build SpaceBattle.sln -c Release --no-restore -m:1 -p:UseSharedCompilation=false` — код 0, два предупреждения CS9057 о версиях анализаторов и компилятора.
- `dotnet test SpaceBattle.sln -c Release --no-restore -m:1 --collect "XPlat Code Coverage" --results-directory artifacts/pr62-final` — код 0, 345/345, пропущено 0. Cobertura показывает 3069/3159 строк (97,15%) и 1339/1462 ветвей (91,58%).
- Не проверено восстановление межсерверных решений после аварийного перезапуска. В текущем протоколе они существуют только в памяти.

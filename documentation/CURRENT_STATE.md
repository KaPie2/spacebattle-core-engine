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

## 02.01.2027 — проверка feature/access-roles на af8a664

Windows, SDK 8.0.400. Оба запуска завершились с кодом 0, по 368 тестов прошли, пропущено 0. При сборке были предупреждения CS9057.

- `dotnet test SpaceBattle.sln --collect "XPlat Code Coverage" --results-directory artifacts/roles-ci` — Debug, строки 5534/6142 (90,10%), ветвления 2054/2719 (75,54%).
- `dotnet test SpaceBattle.sln -c Release --collect "XPlat Code Coverage" --results-directory artifacts/roles-release` — строки 4540/5041 (90,06%), ветвления 2083/2707 (76,95%).

По счётчикам Cobertura [НФ-02](PROJECT_SPEC.md) не выполнено по ветвлениям. При неизменном знаменателе в Release нужно покрыть ещё 354 исхода. [Workflow](../.github/workflows/ci.yml) отбрасывает дробную часть покрытия строк перед сравнением в комментарии PR. Сам GitHub Actions не запускали.

## 02.01.2027 — после аудита сценариев на feature/access-roles

Рабочая копия поверх `af8a664`, Windows, SDK 8.0.400. Добавлено 143 тестовых случая. [Карта тестов](PROJECT_MAP.md) включает правила, режимы, бой, снимки, настройки, доступ и проксирование. Состав измеряемых сборок и порог не менялись.

- Целевые прогоны Release по фильтрам `FullyQualifiedName~BoundaryTests`, `FullyQualifiedName~ServerConfigurationTests` и `FullyQualifiedName~HttpServerTests` прошли с кодом 0.
- `dotnet build SpaceBattle.sln --configuration Release` завершился с кодом 0. При компиляции есть предупреждения CS9057.
- `dotnet test SpaceBattle.sln --configuration Release --collect "XPlat Code Coverage" --results-directory artifacts/roles-final-release` — код 0, 511 прошли, 0 упали, 0 пропущены. Строки 4862/5042 (96,43%), ветвления 2507/2707 (92,61%).
- Та же команда с `--configuration Debug` и `--results-directory artifacts/roles-final-debug` — код 0, 511 прошли, 0 упали, 0 пропущены. Строки 5930/6143 (96,53%), ветвления 2499/2719 (91,91%).
- В обоих отчётах для каждой метрики проверено `covered * 10 > valid * 9`. В Release остались 200 непокрытых исходов, в том числе в запуске сервера, транспорте и координации переноса. Покрытие процессов, запущенных отдельно от тестового хоста, из этих счётчиков не следует.
- `dotnet format SpaceBattle.sln --verify-no-changes` не прошёл. Повтор с `--no-restore` вернул 2, замечания WHITESPACE только в неизменённых ShipServerIntegrationTests.cs, WorkerBalancingTests.cs и WorkerTransferTests.cs. С `--include` для изменённых C#-файлов код 0.

## 02.01.2027 — П5 на feature/access-roles, edd659d

Windows, SDK 8.0.400. [Матрица, локальные сценарии, команды запуска и границы доказательства](p5/AUDIT.md). Проверялся коммит с ролями и расширенными тестами. Изменений исполнения сервера в рамках аудита нет.

- `dotnet build SpaceBattle.sln --configuration Release` завершился с кодом 0. `dotnet test SpaceBattle.sln --configuration Release --no-build --collect "XPlat Code Coverage" --logger "trx;LogFileName=p5.trx" --results-directory artifacts/p5-edd659d` — код 0, 511 прошли, пропущено и упало 0. Cobertura одного запуска — строки 4862/5042 (96,43%), ветвления 2507/2707 (92,61%).
- Отдельная диагностика с CustomAfterMicrosoftCommonTargets — код 0, 8 наблюдений воспроизведены. Сюда входят дефекты D1–D5, поведение D6 и возврат scope при ошибке регистрации. В основной счётчик они не включены. После обычной сборки повторная репетиция — код 0, 17 из 17, в TRX нет P5Probe.
- `dotnet format SpaceBattle.sln --verify-no-changes` — код 2. WHITESPACE в ShipServerIntegrationTests.cs (28–29), WorkerBalancingTests.cs (53) и WorkerTransferTests.cs (108–109). В CI проверка порога остаётся открытой задачей К2.
- `python scripts/check_harness.py`, `python -m unittest discover -s scripts/tests` (7 тестов), `node --check SpaceBattle.Server/wwwroot/monitor.js` и `git diff --check` прошли. Проверялись локальные процессы. Физические ноутбуки, браузерный сценарий, GitHub Actions и аварийный перезапуск владельца в эту проверку не входили.

## 02.01.2027 — повторный П5 после D1–D3, feature/access-roles поверх edd659d

Windows, SDK 8.0.400, рабочее дерево. [Отчёт и сценарии](p5/AUDIT.md). Целевая выборка SessionAdmission, ModeBoundary и CombatBoundary прошла 43/43. Сборка Release прошла с предупреждениями CS9057. Для каждой конфигурации взят один отчёт Cobertura из соответствующего запуска.

| Запуск | Прошли | Строки | Ветвления |
| --- | --- | --- | --- |
| Release, artifacts/p5-release | 523/523 | 4974/5162 (96,36%) | 2563/2779 (92,23%) |
| Debug, artifacts/p5-debug | 523/523 | 6091/6310 (96,53%) | 2557/2795 (91,48%) |

Репетиция в artifacts/p5-demo-new прошла 29/29, включая 12 новых сценариев. В TRX репетиции и полного Release нет P5Probe. Отдельно в artifacts/p5-probes-repeat воспроизведены четыре наблюдения, включая D4, D5, D6 и возврат scope. Условия преподавателя по-прежнему неизвестны. Браузер, физическая сеть, восстановление после гибели процесса и GitHub Actions не проверялись.

Форматирование изменённых C# прошло. Полный dotnet format вернул 2 с прежними замечаниями в трёх тестовых файлах, перечисленных выше. Проверка документации, семь тестов скриптов, синтаксис monitor.js и git diff --check прошли.

## 02.01.2027 — D4, feature/access-roles поверх edd659d и D1–D3

До исправления упали 5 из 8 примеров CollisionUsesExecutedStep, включая пропущенное столкновение и преждевременный урон. После изменения прошли 64/64 целевых теста и 539/539 тестов решения в Release. Сборка Release успешна. По счётчикам Cobertura в artifacts/d4-release покрыты 5005/5193 строк (96,38%) и 2576/2793 ветвлений (92,23%). Debug после D4 не запускался.

Форматирование четырёх изменённых файлов решения прошло. Полная проверка вернула 2 из-за тех же трёх файлов. Проверка документации и git diff --check прошли. Сценарий CrossedShip перенесён из диагностики в [штатный набор](../SpaceBattle.Lib.Tests/Server/CombatBoundaryTests.cs).

## 02.01.2027 — D5, feature/gameplay-fixes поверх e55513a

До исправления пять проверок выявили ошибки углов и дрейф скорости с 5 до 6. В итоговой версии прошли 87 целевых проверок, включая повторную доставку пакета переноса и восстановление между поворотами. В снимке скорость записывается отдельно только при потере точности проекции.

Локально прошли dotnet format SpaceBattle.sln --no-restore --verify-no-changes и сборка Release без предупреждений. Команда dotnet test SpaceBattle.sln -c Release --no-build --collect "XPlat Code Coverage" завершилась успешно. Прошли 548 из 548 тестов. Покрыто 5036 из 5226 строк (96,36%) и 2605 из 2825 ветвлений (92,21%).

## 02.01.2027 — D6, feature/gameplay-fixes поверх b46ff3e

До изменения Move получал HTTP 202 после перезапуска при выходе, победе и поражении. В [SessionRecoveryTests](../SpaceBattle.Lib.Tests/Server/SessionRecoveryTests.cs) команда после восстановления получает HTTP 400 до нового старта. Проверены сохранение исхода, сброс стартовых параметров, отмена двух шагов после одного исполненного, режим programmed/bot, чтение старого формата и отказ при противоречивых данных.

Прошли 69 целевых тестов и 554 из 554 при запуске dotnet test SpaceBattle.sln -c Release --no-build --collect "XPlat Code Coverage". Покрытие строк 5118/5308 (96,42%), ветвлений 2695/2913 (92,51%). Сборка Release, проверка форматирования и node --check SpaceBattle.Server/wwwroot/monitor.js прошли. Сценарий в браузере повторно не запускался.

## 02.01.2027 — D5.1 и D6.1 на feature/gameplay-fixes поверх 5ee2319

Windows, SDK 8.0.400. До исправлений упали 6 из первых 7 новых сценариев. После правок прошёл 41 целевой тест, включая межпроцессный перенос. Полный запуск Release с XPlat Code Coverage в artifacts/fix56-release прошёл 562/562 без пропусков. По счётчикам Cobertura покрыты 5136/5325 строк и 2706/2921 ветвлений.

Сборка Release и форматирование изменённых файлов прошли. Полный dotnet format вернул код 2 из-за WHITESPACE в ShipServerIntegrationTests.cs, WorkerBalancingTests.cs и WorkerTransferTests.cs. Проверка документации и git diff --check прошли.

## 02.01.2027 — К1 на feature/gameplay-fixes поверх a5286c2

Шесть целевых проверок с реальными App.Scopes прошли. В штатный набор включены успешная регистрация и исключение после регистрации. В обоих случаях восстановлены прежний scope и его значение по тому же ключу. Существующие проверки покрывают исполнение команды, ошибку обработчика и две игры на одном и двух воркерах.

Сборка Release прошла. В artifacts/k1-release прошли 564 из 564 тестов без пропусков. Покрыты 5136/5325 строк и 2706/2921 ветвлений. Форматирование нового теста прошло, общий dotnet format вернул код 2 с теми же тремя файлами. Проверка документации и git diff --check прошли.

## 02.01.2027 — К2 на feature/gameplay-fixes поверх 7ede4c7

На Windows с SDK 8.0.400 сборка Release прошла с предупреждениями CS9057. После неё dotnet test с --no-build и XPlat Code Coverage вернул 0, прошли все 564 теста. Новый скрипт вернул 0. В свежем каталоге artifacts/k2-9214b8b2-f5d3-4252-8199-a8c51b4b1903 покрыты 5136/5325 строк (96,45%) и 2706/2921 ветвлений (92,64%). Вывод для GITHUB_OUTPUT совпал с итогом консоли.

Прошли все 10 тестов скриптов, включая отдельные проверки границы 90% для каждой метрики и невалидных отчётов. YAML разобран локально. Проверка документации и git diff --check прошли. Общий dotnet format вернул код 2 в тех же трёх тестовых файлах. Локально сборка и тесты запускались независимо от форматирования. В CI ошибка форматирования остановит job до тестов. GitHub Actions на Ubuntu с SDK 9 и публикация комментария на PR не проверялись.

Повторная проверка К2 после исправления 12 замечаний WHITESPACE. В ShipServerIntegrationTests.cs, WorkerBalancingTests.cs и WorkerTransferTests.cs изменены только пробельные символы. Команда `dotnet format --verify-no-changes` из CI вернула 0, сборка Release прошла с двумя предупреждениями. В artifacts/k2-final-fd409124-96b2-4d20-9f17-a69dc2ec607a прошли 564 из 564 тестов без пропусков. Скрипт проверки покрытия вернул 0 для 5136/5325 строк (96,45%) и 2705/2921 ветвлений (92,61%). Все 10 тестов скриптов прошли.

## 02.01.2027 — К4 на feature/gameplay-fixes поверх fce692b

Адаптирована реализация из feature/long-running-actions на b1ee021. В [проверке с ScheduledGame](../SpaceBattle.Lib.Tests/IoC/ContinuousActionTests.cs) после остановки A журнал содержит A, B, B, ordinary, B. После остановки B очередь пуста. В GameServerRuntime после двух шагов и команды остановки счётчик Pending возвращается к нулю, один воркер остаётся запущенным. Отказ первой отправки, операции и отправки продолжения освобождает ID. Прежняя команда остановки не затрагивает следующий запуск с тем же именем.

Целевые тесты прошли 31/31. Форматирование решения, сборка Release и полный запуск тестов вернули 0. В artifacts/k4-89448d6d-e0e7-4008-86a8-e12ae8e9f693 прошли 574/574 без пропусков. Скрипт К2 вернул 0, строки 5189/5377 (96,50%), ветвления 2737/2953 (92,69%). Проверка документации и git diff --check прошли.

## 02.01.2027 — К5 на feature/gameplay-fixes поверх 9312c6e

До исправления [тест отказа записи топлива](../SpaceBattle.Lib.Tests/Commands/MoveShipCommandTests.cs) обнаружил новую позицию в словаре при старой позиции Ship. После исправления отказ сохраняет исходные поля без новых событий. Повтор перемещает корабль из [1,2] в [4,6], снижает топливо с 15 до 10 и добавляет два события. [Тесты менеджера](../SpaceBattle.Lib.Tests/Transactions/TransactionTests.cs) проверяют восстановление при исключении после записи и продолжение отката при ошибке восстановления.

Целевые тесты прошли 58/58. Проверка форматирования и сборка Release прошли. Полный запуск с XPlat Code Coverage прошёл 579/579 без пропусков. Для artifacts/k5-bfbaf41d-1ea3-4860-96c1-d4248e2e54e5 скрипт check_coverage.py подтвердил строки 5214/5403 (96,50%) и ветвления 2755/2971 (92,73%).

## 02.01.2027 — К6 на feature/gameplay-fixes поверх 889b8f2

В [тестах предрасчёта](../SpaceBattle.Lib.Tests/Collisions/BitmaskCollisionCheckerTests.cs) все 1600 записей модели ADR-032 совпали с прямой проверкой клеток. На уровне узкой фазы проверены крайние относительные скорости. [Серверные тесты](../SpaceBattle.Lib.Tests/Server/CombatBoundaryTests.cs) подтвердили встречу носами при курсах 0° и 180° на разных ячейках сетки и промах при изменении одного курса.

Целевые тесты прошли 69/69. Проверка форматирования, сборка Release и полный запуск с XPlat Code Coverage вернули 0. Прошли 589/589 без пропусков. Для artifacts/k6-42a5854a-0c12-4289-a063-5b577738b1c5 скрипт check_coverage.py подтвердил строки 5347/5536 (96,59%) и ветвления 2852/3069 (92,93%). При компиляции целевых тестов SDK 8 сообщил CS9057 о версии анализаторов.

## 02.01.2027 — К7 на feature/gameplay-fixes поверх 21919e5

В подсистеме [CodeGeneration](../SpaceBattle.Lib/CodeGeneration) убраны операторы `if`, добавлена ранняя валидация сигнатур интерфейсов (методы, индексаторы, события, `init`-свойства, открытые generic-интерфейсы → `NotSupportedException`, неинтерфейсные типы → `ArgumentException`, `null` → `ArgumentNullException`), поддержка write-only, массивных и закрытых generic-свойств в сгенерированном коде, а также потокобезопасный ограниченный кэш скомпилированных команд регистрации [AdapterRegistrationCache](../SpaceBattle.Lib/CodeGeneration/AdapterRegistrationCache.cs) (`DefaultMaxEntries = 256`) по ключу `(InterfaceType, AdapterSource, RegistrationSource)`.

В [RegisterAdapterCommandTests](../SpaceBattle.Lib.Tests/CodeGeneration/RegisterAdapterCommandTests.cs) проверены переиспользование одной скомпилированной сборки и изоляция `IoC`-зависимостей между scopes, отсутствие роста числа `DynamicAdapter_*` сборок при 20 повторных регистрациях, перекомпиляция при смене `Adapters.Template`, вытеснение из кэша при достижении порога, а также исполнение write-only, generic и массивных свойств и отказ на неподдерживаемых сигнатурах.

Целевые тесты `CodeGeneration` прошли 27/27; полный прогон `dotnet test SpaceBattle.sln --configuration Release --nologo --collect "XPlat Code Coverage"` прошёл **594/594** без пропусков, `scripts/check_coverage.py` подтвердил `lines 5443/5630 (96.68%), branches 2853/3067 (93.02%)`, `dotnet format SpaceBattle.sln --no-restore --verify-no-changes` вернул `0`.

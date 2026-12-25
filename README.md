# SpaceBattle

[![CI Pipeline](https://github.com/KaPie2/spacebattle-core-engine/actions/workflows/ci.yml/badge.svg)](https://github.com/KaPie2/spacebattle-core-engine/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/badge/Coverage-%3E90%25-brightgreen.svg)]()

Учебный проект по объектно-ориентированному анализу и проектированию: игровое ядро и сервер космических боёв. Клиенты задают действия кораблей, сервер последовательно исполняет команды каждой игры. Главная инженерная цель — добавлять правила композициями и регистрациями IoC, сохраняя изоляцию игр и проверяемые контракты.

В рабочем дереве есть библиотека .NET 8, HTTP/WebSocket-хост и тесты. Команды, адаптеры, обработка ошибок, потоки, маршрутизатор и планировщик реализованы. К HTTP-хосту добавлена доставка результатов через WebSocket; выполнение новых тестов ещё ожидается. Перенос и восстановление остаются отдельными этапами. Точное состояние: [сводка проверок](documentation/CURRENT_STATE.md).

## С чего начать

- Агенту: [AGENTS.md](AGENTS.md), затем [карта проекта и зависимостей](documentation/PROJECT_MAP.md).
- Разработчику: [описание и бизнес-требования](documentation/PROJECT_SPEC.md), [контракты](documentation/CONTRACTS.md), [проверки](documentation/TESTING.md).
- Для планирования: [roadmap](ROADMAP.md), [архитектурные решения](DECISIONS.md), [правила формулирования требований](documentation/REQUIREMENTS_POLICY.md).
- Полный навигатор: [documentation/README.md](documentation/README.md).

## Сборка и тесты

Нужны .NET SDK, поддерживающий `net8.0`, и .NET 8 runtime для тестов. Проекты используют xUnit, Moq, Coverlet и Roslyn; учебные `Common/core.dll` и `Common/scopes.dll` включены в репозиторий.

```powershell
dotnet restore SpaceBattle.sln
dotnet format SpaceBattle.sln --verify-no-changes
dotnet build SpaceBattle.sln --configuration Release
dotnet test SpaceBattle.sln --configuration Release --collect "XPlat Code Coverage"
```

Инструкция запуска и контракт HTTP приведены ниже.

## Структура

| Каталог | Назначение |
| --- | --- |
| [SpaceBattle.Lib](SpaceBattle.Lib) | Команды, геометрия, кодогенерация, коллизии, IoC, потоки и прикладные серверные контракты |
| [SpaceBattle.Lib.Tests](SpaceBattle.Lib.Tests) | Модульные и интеграционные тесты; каталоги соответствуют подсистемам |
| [SpaceBattle.Server](SpaceBattle.Server) | ASP.NET Core хост, POST /commands и WebSocket /ws/results |
| [Common](Common) | Внешний учебный runtime IoC/scopes |
| [documentation](documentation) | Самостоятельная спецификация, карта, текущее состояние и контекст |
| [skills](skills) | Пять навыков агента; выбор задаётся в AGENTS.md |
| [scripts](scripts) | Локальная проверка Markdown-ссылок и структуры навыков |

## Команда ФИТ-241

Добролежа Олеся Игоревна, Пирогова Екатерина Алексеевна, Фирстова Ксения Максимовна.

## Запуск HTTP-сервера

`SpaceBattle.Server` — запускаемый ASP.NET Core проект для .NET 8. Из корня репозитория:

```shell
dotnet run --project SpaceBattle.Server --configuration Release
```

Настройки находятся в `SpaceBattle.Server/appsettings.json`: адрес `http://127.0.0.1:5080`, два воркера, по два executor-а, две игры, квант 10 мс. `WorkerCount` задаёт число диспетчеров, `ExecutorsPerWorker` — фиксированное число исполнительных потоков каждого воркера (при отсутствии настройки — 1). `QueueCapacity` ограничивает все принятые незавершённые команды **на воркер**, включая inbox, очереди игр, поступления во время кванта и текущее исполнение. Игры распределяются при запуске по порядку конфигурации. Разные игры одного воркера могут выполняться параллельно; команды одной игры — только последовательно. Для двух воркеров по два executor-а создаётся шесть рабочих потоков: два диспетчера и четыре исполнителя, без учёта потоков .NET/сети.

Пример запроса из файла `SpaceBattle.Server/requests/move.json`:

```json
{
  "gameId": "game-1",
  "command": "Move",
  "arguments": { "objectId": "ship-1" },
  "generation": 0,
  "commandId": "move-1"
}
```

Из второго терминала, также из корня репозитория:

```shell
curl -i -H "Content-Type: application/json" --data-binary "@SpaceBattle.Server/requests/move.json" http://127.0.0.1:5080/commands
```

В Windows PowerShell используйте `curl.exe`, чтобы не вызвать псевдоним PowerShell. Ожидаемый ответ — HTTP `202` и `{"accepted":true,"reason":null,"commandId":"move-1"}`. Он подтверждает принятие команды на обработку. После исполнения в терминале сервера появится `Executed Move` с `position=[1,2]`. Повторный запрос снова выполняет движение; `commandId` сейчас используется для сопоставления ответа и лога, без дедупликации. `generation` должна совпадать с поколением игры в конфигурации; автоматической смены поколений пока нет.

| HTTP | Причина |
| --- | --- |
| `202` | Команда принята в очередь. |
| `400` | Неверный запрос, неподдерживаемая команда или аргументы; ошибочный JSON отклоняется HTTP-слоем. |
| `404` | Игра не найдена. |
| `409` | `generation` не совпадает с конфигурацией игры или указанный канал результата недоступен. |
| `429` | Достигнут лимит принятых команд воркера или результатов канала. |
| `503` | Приём остановлен. После завершения HTTP-хоста соединение уже недоступно. |

Путь выполнения: `CommandEndpoint` → сервис из №54 → `GameServerRuntime` → `GameCommandRouter` → `GameWorker` → `ScheduledGame`. Фабрика проверяет аргументы на входе, а игровая команда и адаптер разрешаются через IoC только при исполнении внутри игрового скоупа. Демонстрационная модель использует словари и существующий `MoveCommand`; интеграция агрегата из №53 выполняется отдельно.

`Ctrl+C` закрывает приём и дожидается всех принятых команд, после чего потоки завершаются через `Join`. Это кооперативная остановка: бесконечную или зависшую `Execute()` сервер принудительно не прерывает. Команды и обработчики ошибок должны завершаться. Квант проверяется между командами.

Демо рассчитано на локальный запуск; аутентификация здесь не реализована. Восстановление и замена упавшего воркера остаются следующими этапами.

## HTTP-команда и результат по WebSocket

При работающем сервере из второго терминала PowerShell, из корня проекта:

```powershell
& ./SpaceBattle.Server/requests/results-demo.ps1
```

[Демо-клиент](SpaceBattle.Server/requests/results-demo.ps1) использует только встроенные .NET/PowerShell API. Он открывает `ws://127.0.0.1:5080/ws/results` с subprotocol `spacebattle.results.v1`, получает `ready` с `resultChannelId`, затем отправляет Move по HTTP с этим каналом и новым commandId. Ожидаемые отдельные строки:

```text
HTTP admission: {"accepted":true,"reason":null,"commandId":"..."}
WS execution: {"gameId":"game-1","generation":0,"commandId":"...","status":"succeeded","error":null,"type":"commandResult","version":1}
```

Каждый запуск исполняет одно движение. Параметры клиента: `-ServerUrl`, `-GameId`, `-Generation`, `-ObjectId`. Сетевое демо в этой сессии не запускалось; показан ожидаемый вывод.

`202` подтверждает только приём. `commandResult` сообщает `succeeded` либо `failed` с кодом `execution_failed`/`error_handler_failed`; ошибка не откатывает уже сделанные изменения. Формат и причины выбора HTTP + WS — ADR-015 в [DECISIONS](DECISIONS.md). Без resultChannelId прежние HTTP-запросы продолжают работать, без сетевого результата.

`MaxResultConnections` ограничивает число WS-сессий (по умолчанию 64), `ResultCapacity` — всё ожидающее отправки по каналу, включая ещё не исполненные команды (128), `ResultSendTimeoutMilliseconds` — отправку и завершающее дренирование (5000 мс). Медленный клиент не блокирует игровой воркер; полный канал даёт HTTP 429. При отключении принятые команды исполняются, но результаты старого канала не восстанавливаются. Автоматического retry и дедупликации нет. Не передавайте ID канала другим клиентам.

При остановке сервер завершает принятую работу и ограниченно дожидается отправки результатов; затем закрывает WS или прерывает зависшую отправку. WS-результат может прийти раньше HTTP-ответа, поэтому клиент сопоставляет сообщения по commandId.

Целевые проверки HTTP/WS и резервирования результатов с настоящим Kestrel и управляемой моделью медленного транспорта:

```shell
dotnet test SpaceBattle.sln --configuration Release --filter "FullyQualifiedName~HttpServerTests|FullyQualifiedName~CommandResultTests"
```

## Восстановление и журнал команд

Из корня в PowerShell выберите свободное имя файла. При успешной остановке сервер заменяет указанный файл.

```powershell
$snapshot = Join-Path $env:TEMP "spacebattle-$([guid]::NewGuid()).json"
dotnet run --project SpaceBattle.Server --no-launch-profile -- --GameServer:SaveSnapshotPath "$snapshot"
```

Откройте [журнал](http://127.0.0.1:5080/monitor.html), отправьте Move в game-1 и сравните commandId у HTTP 202 и результата. Дождитесь позиции [1,2]. Завершите сервер через Ctrl+C и дождитесь выхода процесса. В том же окне выполните

```powershell
dotnet run --project SpaceBattle.Server --no-launch-profile -- --GameServer:RestoreSnapshotPath "$snapshot" --GameServer:SaveSnapshotPath "$snapshot"
```

Страница переподключится. Проверьте прежние позицию и топливо, отправьте Move и дождитесь [2,4]. Серверная Move в этой ветке меняет только позицию. Изменение топлива внутри игры и восстановление проверяет HttpServer_SavesAfterDrain_RestoresAndContinuesMovement. Пути сохранения и загрузки по умолчанию не заданы.

Для демонстрации аварии без специальной сетевой команды выполните `dotnet test SpaceBattle.sln -c Release --filter FullyQualifiedName~FatalExecutorFailure_JoinsLiveLeaseBeforeReplacement`. [Контракты API и снимка](documentation/CONTRACTS.md).

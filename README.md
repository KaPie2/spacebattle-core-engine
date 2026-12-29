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
| [SpaceBattle.Lib](SpaceBattle.Lib) | Команды, геометрия, кодогенерация, коллизии, IoC, потоки, агрегат `Ship`, транзакции и прикладные серверные контракты |
| [SpaceBattle.Lib.Tests](SpaceBattle.Lib.Tests) | Модульные и интеграционные тесты; каталоги соответствуют подсистемам |
| [SpaceBattle.Server](SpaceBattle.Server) | ASP.NET Core хост, POST /commands и WebSocket /ws/results |
| [Common](Common) | Внешний учебный runtime IoC/scopes |
| [documentation](documentation) | Самостоятельная спецификация, карта, текущее состояние и контекст |
| [skills](skills) | Пять навыков агента; выбор задаётся в AGENTS.md |
| [scripts](scripts) | Локальная проверка Markdown-ссылок и структуры навыков |

## Команда ФИТ-241

Добролежа Олеся Игоревна, Пирогова Екатерина Алексеевна, Фирстова Ксения Максимовна.

## Два игрока на одном сервере по Wi-Fi

Подключите оба ноутбука к одной доверенной сети Wi-Fi. Только хосту нужны репозиторий и .NET 8 SDK. Второму игроку достаточно браузера. Для этого сценария не запускайте `start-laptop.ps1` — он предназначен для переноса между двумя серверами.

1. На хосте откройте PowerShell в корне проекта. Выполните `ipconfig` и найдите IPv4-адрес адаптера Wi-Fi.
2. Запустите сервер следующими командами. Введите найденный адрес, например `192.168.1.23`. Оставьте терминал открытым.

   ```powershell
   $serverIp = Read-Host "IPv4 Wi-Fi"
   Write-Host "http://${serverIp}:5080/monitor.html?game=game-1"
   dotnet run --project SpaceBattle.Server -c Release --no-launch-profile -- --urls "http://${serverIp}:5080"
   ```

3. После сообщения `Now listening on` откройте напечатанную ссылку на **обоих** ноутбуках. Адрес в ссылке у обоих один и тот же. `127.0.0.1` на втором ноутбуке указывает на него самого.
4. Хост выбирает «В реальном времени» → «Второй игрок» → «Начать игру». Второй игрок закрывает окно выбора режима кнопкой «Закрыть». В игре `game-1` хост выбирает `ship-1`, второй игрок — `ship-2`. Нажмите по очереди «Лететь» и проверьте, что движение обоих кораблей видно на обоих экранах.
5. Для остановки нажмите Ctrl+C на хосте. Состояние по умолчанию хранится в памяти процесса.

Если страница открывается только на хосте, на втором ноутбуке выполните `Test-NetConnection 192.168.1.23 -Port 5080`, подставив адрес хоста. Проверьте доступность TCP 5080 в частной сети и отсутствие изоляции клиентов Wi-Fi. У игры нет авторизации и закрепления кораблей за игроками. Не публикуйте порт в интернете.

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

В Windows PowerShell используйте `curl.exe`, чтобы не вызвать псевдоним PowerShell. Ожидаемый ответ — HTTP `202` и `{"accepted":true,"reason":null,"commandId":"move-1"}`. Он подтверждает принятие команды на обработку. После исполнения в терминале сервера появится `Executed Move` с `position=[3,0]`. Повторный запрос снова выполняет движение; `commandId` сейчас используется для сопоставления ответа и лога, без дедупликации. `generation` должна совпадать с поколением игры в конфигурации; автоматической смены поколений пока нет.

| HTTP | Причина |
| --- | --- |
| `202` | Команда принята в очередь. |
| `400` | Неверный запрос, неподдерживаемая команда или аргументы; ошибочный JSON отклоняется HTTP-слоем. |
| `404` | Игра не найдена. |
| `409` | `generation` не совпадает с конфигурацией игры или указанный канал результата недоступен. |
| `429` | Заполнена очередь воркера, буфер команд при переносе или канал результатов. |
| `503` | Приём остановлен. После завершения HTTP-хоста соединение уже недоступно. |

Путь выполнения: `CommandEndpoint` → сервис из №54 → `GameServerRuntime` → `GameCommandRouter` → `GameWorker` → `ScheduledGame`. Фабрика проверяет аргументы на входе, а игровая команда и адаптер разрешаются через IoC только при исполнении внутри игрового скоупа. Демонстрационная модель использует словари и существующий `MoveCommand`; интеграция агрегата из №53 выполняется отдельно.

`Ctrl+C` закрывает приём и дожидается всех принятых команд, после чего потоки завершаются через `Join`. Это кооперативная остановка: бесконечную или зависшую `Execute()` сервер принудительно не прерывает. Команды и обработчики ошибок должны завершаться. Квант проверяется между командами.

Демо рассчитано на локальный запуск. Для ручного переноса используется отдельный ключ оператора. Порядок сохранения и восстановления описан в разделе «Восстановление и журнал команд».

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

## Автоматическая балансировка между воркерами

В [appsettings.json](SpaceBattle.Server/appsettings.json) включена секция `GameServer.Balancing`. Раз в секунду сервер проверяет, есть ли воркер, у которого все исполнители заняты и ещё одна игра ждёт. Если у другого воркера есть свободный исполнитель и место для всех команд этой игры, сервер может передать ему ожидающую игру. Выполняемая команда продолжает работу на прежнем воркере.

| Параметр | Значение в демо | Назначение |
| --- | --- | --- |
| `Enabled` | `true` | Включает фоновую проверку независимо от ключа оператора |
| `IntervalMilliseconds` | 1000 | Интервал замеров в миллисекундах |
| `RequiredSamples` | 3 | Сколько замеров подряд должны указывать на ту же пару воркеров |
| `CooldownSeconds` | 30 | Общая пауза после попытки, затем серия замеров начинается заново |

В штатном демо две игры и по два исполнителя у каждого воркера. Даже если обе игры окажутся вместе, исполнителей хватит. Для воспроизводимого показа запустите из корня проекта

```powershell
dotnet test SpaceBattle.sln -c Release --filter "FullyQualifiedName~AutoBalance_MovesWaitingGame"
```

Тест поднимает HTTP-сервер с двумя воркерами, одним исполнителем на каждом и тремя играми. У первого воркера `game-1` занимает исполнителя, а `game-3` получает команду. Тест проверяет, что второй воркер успевает выполнить её до освобождения первого. Запрос на перенос не отправляется. Успешный перенос виден в журнале по записи `Balanced game`.

Для режима только с ручным управлением задайте `$env:GameServer__Balancing__Enabled = 'false'` перед запуском. Без секции настроек фоновая проверка выключена.

## Ручной перенос игры между воркерами одного сервера

Во время переноса новые команды ждут у прокси игры. `GameServer.LateCommandCapacity` ограничивает этот буфер для одной игры (по умолчанию 32 команды). Они также входят в общую квоту исходного воркера. При исчерпании любого лимита `POST /commands` возвращает HTTP 429 с причиной `QueueFull`. Другие игры могут использовать оставшуюся квоту.

Служебные маршруты выключены по умолчанию. Для локального показа откройте два терминала PowerShell из корня проекта. Введите одинаковый временный ключ оператора длиной от 32 символов в обоих терминалах. Не храните его в клиентском коде. За пределами loopback передавайте ключ только по HTTPS.

Первый терминал запускает сервер с двумя воркерами из штатной конфигурации.

```powershell
$env:WorkerControl__Key = Read-Host 'Временный ключ оператора'
dotnet run --project SpaceBattle.Server --configuration Release --no-launch-profile
```

Во втором терминале проверьте назначение игр, выполните движение, перенесите игру и повторите движение.

```powershell
$server = 'http://127.0.0.1:5080'
$headers = @{ 'X-Worker-Key' = (Read-Host 'Временный ключ оператора') }
Invoke-RestMethod "$server/internal/workers" -Headers $headers | ConvertTo-Json -Depth 5
$move = Get-Content -Raw SpaceBattle.Server/requests/move.json | ConvertFrom-Json
Invoke-RestMethod "$server/commands" -Method Post -ContentType application/json -Body ($move | ConvertTo-Json)
Invoke-RestMethod "$server/internal/games/game-1/transfer-worker" -Method Post -Headers $headers -ContentType application/json -Body '{"targetWorkerId":"worker-2"}'
Invoke-RestMethod "$server/internal/workers" -Headers $headers | ConvertTo-Json -Depth 5
$move.commandId = 'move-after-transfer'
Invoke-RestMethod "$server/commands" -Method Post -ContentType application/json -Body ($move | ConvertTo-Json)
```

Ожидается ответ `Transferred`. Игра `game-1` исчезнет из списка `worker-1` и появится рядом с `game-2` у `worker-2`. В журнале сервера позиция первого корабля последовательно изменится на [3,0] и [6,0]. HTTP 202 подтверждает только приём движения. Для обратного переноса укажите `worker-1`. При ответе 429 игра остаётся у исходного владельца. Разрыв связи не отменяет начатый перенос, поэтому перед повтором проверьте список воркеров.

## Восстановление и журнал команд

Из корня в PowerShell выберите свободное имя файла. При успешной остановке сервер заменяет указанный файл.

```powershell
$snapshot = Join-Path $env:TEMP "spacebattle-$([guid]::NewGuid()).json"
dotnet run --project SpaceBattle.Server --no-launch-profile -- --GameServer:SaveSnapshotPath "$snapshot"
```

Откройте [журнал](http://127.0.0.1:5080/monitor.html), отправьте Move в game-1 и сравните commandId у HTTP 202 и результата. Дождитесь позиции [3,0]. Завершите сервер через Ctrl+C и дождитесь выхода процесса. В том же окне выполните

```powershell
dotnet run --project SpaceBattle.Server --no-launch-profile -- --GameServer:RestoreSnapshotPath "$snapshot" --GameServer:SaveSnapshotPath "$snapshot"
```

Страница переподключится. Проверьте прежние позицию и топливо, отправьте Move и дождитесь [6,0]. При начальном запасе 100 и расходе 1 после двух движений останется 98. Командой dotnet test SpaceBattle.sln -c Release --filter FullyQualifiedName~TransferRecovery можно отдельно проверить перенос, сбой, восстановление координат, топлива и углов. Пути сохранения и загрузки по умолчанию не заданы.

Для демонстрации аварии без специальной сетевой команды выполните `dotnet test SpaceBattle.sln -c Release --filter FullyQualifiedName~FatalExecutorFailure_JoinsLiveLeaseBeforeReplacement`. [Контракты API и снимка](documentation/CONTRACTS.md).

## Перенос между двумя серверами

### Демонстрация с двух ноутбуков Windows

Используйте одинаковую сборку на обоих ноутбуках. Перед переносом дождитесь завершения программы ходов. Если проверка связи не прошла, игра остаётся доступной на источнике. Если пропал ответ после отправки, монитор автоматически запрашивает решение. При продолжающемся сбое восстановите связь и нажмите «Сверить перенос» на исходном узле. До завершения операции оставьте оба процесса запущенными. Причину сетевого сбоя ищите в консоли источника.

Подключите оба ноутбука к одной доверенной сети с доступом между устройствами. В корне проекта с .NET 8 SDK запустите на первом ноутбуке `./scripts/start-laptop.ps1 -Role A`, а на втором `./scripts/start-laptop.ps1 -Role B`. Каждый вводит свой IPv4 Wi-Fi. Для входящих соединений требуется TCP 5443 от второго компьютера. В гостевой сети устройства могут быть изолированы.

Обменяйтесь строками A|… и B|… через личный канал. Вставьте на каждом компьютере строку второго участника. Строка A содержит временный секрет. При перезапуске заново запустите обе стороны и повторите обмен. Срок сертификатов составляет 8 часов.

Откройте [монитор A](http://127.0.0.1:5191/monitor.html) на первом ноутбуке и [монитор B](http://127.0.0.1:5192/monitor.html) на втором. Для проверки используйте свежую game-1 с ручным управлением.

1. На A начните игру, нажмите «Лететь» и дождитесь [3,0]. Выберите B и перенесите игру.
2. Оставьте вкладку A открытой. После появления «Игра на B · через A» нажмите «Лететь». Дождитесь «выполнено» и позиции [6,0].
3. На B выберите game-1. Закройте окно старта, если оно открыто. Проверьте [6,0] без запуска новой партии. С этого монитора верните игру на A.
4. Нажмите «Лететь» в оставшейся вкладке B. На A проверьте [9,0] и топливо 97. Завершите оба процесса через Ctrl+C.

Обратный перенос запускает текущий владелец. Оба процесса нужны, пока игроки пользуются старым адресом.

### Два процесса на одном компьютере

Для показа через интерфейс выполните команды запуска A и B ниже с дополнительным параметром `--Migration:LocalMonitor true` у обоих процессов. Используйте один общий ключ для двух серверов. Например, в PowerShell до запуска обоих узлов задайте `$env:Migration__SharedKey = [guid]::NewGuid().ToString("N")` и скопируйте полученное значение во второй терминал.

Откройте [монитор A](http://127.0.0.1:5080/monitor.html) и [монитор B](http://127.0.0.1:5081/monitor.html). Повторите шаги выше. После переноса вкладка сохраняет адрес, журнал и WebSocket.

LocalMonitor предназначен для локальной демонстрации на 127.0.0.1. Доступ к управлению переносом получают локальные пользователи компьютера. По умолчанию этот режим выключен.

Запуск из корня без настройки портов и ключей

```powershell
dotnet test SpaceBattle.sln -c Release --filter "FullyQualifiedName~RemoteTransferProcessTests|FullyQualifiedName~ServerExport"
```

Для ручной проверки выполните `dotnet build SpaceBattle.sln -c Release`. Откройте три терминала в корне проекта. Задайте одинаковую переменную окружения Migration__SharedKey длиной от 32 символов во всех терминалах. Параметры запуска второго узла переименуют обе стартовые игры, чтобы идентификаторы не пересекались.

```powershell
# Первый терминал
dotnet run --project SpaceBattle.Server -c Release --no-build --no-launch-profile -- --GameServer:ServerId A --Migration:Peers:B http://127.0.0.1:5081
# Второй терминал
dotnet run --project SpaceBattle.Server -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081 --GameServer:ServerId B --GameServer:Games:0:Id game-3 --GameServer:Games:1:Id game-4 --Migration:Peers:A http://127.0.0.1:5080
```

В третьем терминале выполните

```powershell
$headers = @{ 'X-Migration-Key' = $env:Migration__SharedKey }
$base = 'http://127.0.0.1:5080'
$result = Invoke-RestMethod "$base/internal/transfers/start" -Method Post -Headers $headers -ContentType application/json -Body '{"gameId":"game-1","targetServerId":"B"}'
$result
if ($result.status -eq 'Completed') {
    Invoke-RestMethod "$base/commands" -Method Post -ContentType application/json -Body '{"gameId":"game-1","command":"Move","arguments":{"objectId":"ship-1"},"generation":0,"commandId":"late"}'
}
```

После выполнения команды [состояние на B](http://127.0.0.1:5081/games/game-1/state) покажет позицию [3,0] и топливо 99. Для Indeterminate используйте [сверку операции](documentation/CONTRACTS.md). Пересылка поддерживает один переход и возврат результатов в исходный WebSocket. Оба процесса должны продолжать работу до окончания сверки.

# SpaceBattle

[![CI Pipeline](https://github.com/KaPie2/OOAaD_4term/actions/workflows/ci.yml/badge.svg)](https://github.com/KaPie2/OOAaD_4term/actions/workflows/ci.yml)

Учебный проект по объектно-ориентированному анализу и проектированию: игровое ядро и сервер космических боёв. Клиенты задают действия кораблей, сервер последовательно исполняет команды каждой игры. Главная инженерная цель — добавлять правила композициями и регистрациями IoC, сохраняя изоляцию игр и проверяемые контракты.

В рабочем дереве есть библиотека .NET 8, HTTP-хост и тесты. Команды, адаптеры, обработка ошибок, потоки, маршрутизатор и планировщик реализованы. HTTP-хост из `feature/server-endpoints` интегрирован в рабочее дерево. WebSocket, перенос и восстановление остаются отдельными этапами. Точное состояние: [сводка проверок](documentation/CURRENT_STATE.md).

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
| [SpaceBattle.Server](SpaceBattle.Server) | ASP.NET Core хост, конфигурация и POST /commands |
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

Настройки находятся в `SpaceBattle.Server/appsettings.json`: адрес `http://127.0.0.1:5080`, два воркера, две игры, квант 10 мс. `QueueCapacity` ограничивает общее количество принятых, но ещё не завершённых команд **на воркер**, включая очередь игры и текущую команду. Игры распределяются между воркерами при запуске по порядку конфигурации. Один воркер может обслуживать несколько игр.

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
| `409` | `generation` не совпадает с конфигурацией игры. |
| `429` | Достигнут лимит принятых команд воркера. |
| `503` | Приём остановлен. После завершения HTTP-хоста соединение уже недоступно. |

Путь выполнения: `CommandEndpoint` → сервис из №54 → `GameServerRuntime` → `GameCommandRouter` → `GameWorker` → `ScheduledGame`. Фабрика проверяет аргументы на входе, а игровая команда и адаптер разрешаются через IoC только при исполнении внутри игрового скоупа. Демонстрационная модель использует словари и существующий `MoveCommand`; интеграция агрегата из №53 выполняется отдельно.

`Ctrl+C` закрывает приём и дожидается всех принятых команд, после чего потоки завершаются через `Join`. Это кооперативная остановка: бесконечную или зависшую `Execute()` сервер принудительно не прерывает. Команды и обработчики ошибок должны завершаться. Квант проверяется между командами.

В этой версии доступен один HTTP-эндпоинт. WebSocket, сетевые уведомления об исполнении, восстановление и замена упавшего воркера — следующие этапы. Демо рассчитано на локальный запуск; аутентификация здесь не реализована.

Проверка сквозных HTTP-сценариев с настоящим Kestrel и рабочими потоками:

```shell
dotnet test --configuration Release --filter FullyQualifiedName~HttpServerTests
```

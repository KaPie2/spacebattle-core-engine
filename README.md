# SpaceBattle

[![CI Pipeline](https://github.com/KaPie2/OOAaD_4term/actions/workflows/ci.yml/badge.svg)](https://github.com/KaPie2/OOAaD_4term/actions/workflows/ci.yml)

Учебный проект по объектно-ориентированному анализу и проектированию: игровое ядро и сервер космических боёв. Клиенты задают действия кораблей, сервер последовательно исполняет команды каждой игры. Главная инженерная цель — добавлять правила композициями и регистрациями IoC, сохраняя изоляцию игр и проверяемые контракты.

В этой ветке есть библиотека .NET 8 и тесты. Команды, адаптеры, обработка ошибок, потоки, маршрутизатор и планировщик реализованы. HTTP-хост подготовлен отдельно в [PR №55](https://github.com/KaPie2/spacebattle-core-engine/pull/55); его код пока не входит в `feature_ioc`. WebSocket, перенос и восстановление остаются отдельными этапами. Точное состояние: [сводка проверок](documentation/CURRENT_STATE.md).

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

Инструкция запуска HTTP-сервера находится в ветке `feature/server-endpoints` (PR №55). В текущей ветке `dotnet run` для решения не является серверной демонстрацией. Существующий сквозной сценарий движения проверяет [GameThreadIntegrationTests](SpaceBattle.Lib.Tests/Integration/GameThreadIntegrationTests.cs).

## Структура

| Каталог | Назначение |
| --- | --- |
| [SpaceBattle.Lib](SpaceBattle.Lib) | Команды, геометрия, кодогенерация, коллизии, IoC, потоки и прикладные серверные контракты |
| [SpaceBattle.Lib.Tests](SpaceBattle.Lib.Tests) | Модульные и интеграционные тесты; каталоги соответствуют подсистемам |
| [Common](Common) | Внешний учебный runtime IoC/scopes |
| [documentation](documentation) | Самостоятельная спецификация, карта, текущее состояние и контекст |
| [skills](skills) | Пять навыков агента; выбор задаётся в AGENTS.md |
| [scripts](scripts) | Локальная проверка Markdown-ссылок и структуры навыков |

## Команда ФИТ-241

Добролежа Олеся Игоревна, Пирогова Екатерина Алексеевна, Фирстова Ксения Максимовна.

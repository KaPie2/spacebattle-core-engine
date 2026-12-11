# IoC scopes и обработка исключений

Актуализировано 10.12.2026 по b802466. Этот документ заменяет прежний разбор с устаревшими путями, reflection и числом 68 тестов. Общая готовность/ограничения — [CURRENT_STATE](CURRENT_STATE.md), ключи — [CONTRACTS](CONTRACTS.md).

## Ответственности и путь ошибки

Каждая игра имеет отдельные регистрации. Команды не выбирают игру по GameId; контекст устанавливает граница исполнения. Реакция на ошибку сама является командой, поэтому политика меняется регистрацией, а не правками MoveCommand.

```mermaid
sequenceDiagram
    participant W as Worker
    participant S as Game scope boundary
    participant C as Domain command
    participant R as Exception router
    participant H as Reaction command
    W->>S: enter game scope
    S->>C: Execute
    C-->>S: exception
    S->>R: resolve Exception.Handler(command, exception)
    R-->>S: ICommand reaction
    S->>H: Execute in game scope
    S-->>W: restore previous in finally
```

Это требуемая композиция границ, а не самостоятельный сетевой хост. ScheduledGame вызывает CommandExecution внутри scoped quantum; host должен связать scope boundary с GameScopeFactory.Execute. Если обработать ошибку уже после восстановления previous, реакция может получить регистрации другого контекста.

## Файлы и роли

| Файл | Роль |
| --- | --- |
| [GameScopeFactory.cs](../SpaceBattle.Lib/Server/Scopes/GameScopeFactory.cs) | Создание scope с callback регистраций; выполнение команды с try/finally restoration |
| [ExceptionhandlerRouter.cs](../SpaceBattle.Lib/IoC/ExceptionhandlerRouter.cs) | Таблица (тип команды, тип исключения) → фабрика реакции и поиск по иерархии |
| [RegisterExceptionRouteCommand.cs](../SpaceBattle.Lib/IoC/RegisterExceptionRouteCommand.cs) | Изменение таблицы отдельной командой; поддерживает SpaceBattle.Lib.ICommand и App.ICommand |
| [RegisterIoCDependencyExceptionHandler.cs](../SpaceBattle.Lib/IoC/RegisterIoCDependencyExceptionHandler.cs) | Один router на настройку scope; регистрирует три ключа: Exception.Handler, Exception.Handler.Register, Commands.Repeated |
| [LogExceptionCommand.cs](../SpaceBattle.Lib/IoC/LogExceptionCommand.cs) | Передаёт диагностическую строку зарегистрированному Action<string> Logger.Log |
| [RepeatedCommand.cs](../SpaceBattle.Lib/IoC/RepeatedCommand.cs) | Содержит RepeatedCommand и RepeatOnceCommand; смена runtime-типа и отправка повтора |
| [CommandExecution.cs](../SpaceBattle.Lib/Threading/CommandExecution.cs) | Execute/catch/выполнение выбранной реакции; используется worker/game |
| [GameThread.cs](../SpaceBattle.Lib/Threading/GameThread.cs) | Собственный цикл/обработчик и обязательный error callback до Start |

## Scope

GameScopeFactory.Create инициализирует App.Scopes, создаёт scope, выполняет callback регистрации в нём и возвращает scope; finally восстанавливает previous. Execute переключает scope на время команды с тем же восстановлением. Системный Set вызывается как `Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope).Execute()`.

Это метод инфраструктурной фабрики, **не класс-команда GameScopeFactory.Execute**. Нет файла GameScopeFactory.Execute.cs и нет reflection-вызова метода Execute. Удалённую InSeparateScopeCommand не восстанавливать по старому пособию.

Scope привязан к потоку runtime. Не переносить assumption о контексте через await. Регистрация роутера в root сделает правила общими; callback создания каждой игры должен настраивать собственные ключи. Для нового server factory важно также место создания команды: смена scope только при Execute не исправляет уже захваченный неверный адаптер.

## Router и приоритет

Handle принимает объекты команды и исключения. Для команды перебираются конкретный тип, базовые классы, интерфейсы, object; для каждого — такая же иерархия исключения. Точное совпадение проверяется раньше общего, а внешний приоритет принадлежит типу команды. Не обещать иной порядок конкурирующих интерфейсных маршрутов без отдельного теста.

Если совпадения нет, возвращается LogExceptionCommand. Она требует Logger.Log, поэтому отсутствие этой регистрации может породить новое исключение. Код не предоставляет безусловно безопасный логгер. Обработчик GameThread/CommandExecution также может бросить ошибку; надзор/политика такого сбоя — будущая работа.

## Ограниченный повтор

```text
исходная команда падает
  → Exception.Handler выбирает RepeatOnceCommand
  → Commands.Repeated оборачивает исходную команду
  → Commands.Send отправляет RepeatedCommand в receiver
  → обычный цикл снова вызывает Execute
  → при повторной ошибке маршрут RepeatedCommand завершает повтор/логирует
```

Тип изменяется, чтобы первый и повторный сбои различались без RetryCount в ICommand. RepeatOnceCommand не исполняет исходную команду прямо из catch. Нужны Commands.Repeated, Commands.Send, receiver и завершающее правило. Если общее правило ICommand снова отправляет любую команду на retry, обёртка не гарантирует конечность. При полном receiver реакция не должна блокировать владельца игры; контракт этого стыка пока требует интеграции.

## Почему такие паттерны

Command — исполняемая реакция; Strategy — выбор политики через IoC; Decorator — RepeatedCommand сохраняет Execute и меняет runtime-тип; цепочка ответственности выражена поиском более общего маршрута. GameScopeFactory отвечает за контекст, router — за выбор, log — за делегирование вывода, retry — за возврат в нормальный pipeline. Это SRP/DIP; новые правила регистрируются без изменения команд (OCP), ICommand остаётся минимальным (ISP).

## Проверки и их пределы

- [ExceptionHandlerRouterTests](../SpaceBattle.Lib.Tests/ExceptionHandlerRouterTests.cs): точные/base/interface маршруты, fallback, приоритет и цепочка retry/log.
- [RegisterIoCDependencyExceptionHandlerTests](../SpaceBattle.Lib.Tests/IoC/RegisterIoCDependencyExceptionHandlerTests.cs): регистрация и изоляция роутеров разных scopes.
- [LogExceptionCommandTests](../SpaceBattle.Lib.Tests/LogExceptionCommandTests.cs): логирование и ошибка отсутствующего логгера.
- [RepeatOnceCommandTests](../SpaceBattle.Lib.Tests/RepeatOnceCommandTests.cs): обёртка и отправка через IoC.
- [GameThreadTests](../SpaceBattle.Lib.Tests/Threading/GameThreadTests.cs): следующая команда после обработанной ошибки.
- [GameWorkerTests](../SpaceBattle.Lib.Tests/Threading/GameWorkerTests.cs): scope boundary проверена тестовой строкой; это не подтверждает реальную App.Scopes integration.

Прямого GameScopeFactoryTests в этой базе нет. Нужны успех/исключение создания и выполнения, восстановление previous и интеграция двух реальных scopes на worker (задача К1). Unit-тесты внешних систем используют моки; изменение поведения проверяется по [TESTING](TESTING.md).

Требования — ЯД-07 и АР-07/08 в [спецификации](PROJECT_SPEC.md); решения — ADR-004/006/007/008/009 в [DECISIONS](../DECISIONS.md).

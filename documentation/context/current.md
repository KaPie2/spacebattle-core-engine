# Передача контекста

25.12.2026. Корень клона, feature/server-resilience от origin/main 27a1ca2d809d3dd10137c7bd6c4f0d773897f297.

## Задача и границы

Реализовать часть Олеси из плана демонстрации. Прочитаны AGENTS, карта, контекст и серверный навык из PR №60 (88a00c1). На входе чистая feature/server-recovery a609b42. Получены main и PR №60, создана новая локальная ветка в том же каталоге. По следующему запросу пользователя изменения собраны в один локальный коммит. Push, открытие PR и merge не выполнялись.

## Что изменилось

- Адаптированы части №58 для пула №59. [WorkerHost](../../SpaceBattle.Lib/Server/Runtime/WorkerHost.cs) отслеживает принятые сообщения до завершения и ждёт все старые потоки до замены.
- [ServerRecoveryBootstrap](../../SpaceBattle.Server/Composition/ServerRecoveryBootstrap.cs) загружает проверенный JSON до допуска команд. Штатное завершение сохраняет состояние после drain и join.
- [Контракт](../CONTRACTS.md) описывает поля корабля и маршруты наблюдения. Данные интерфейса публикует поток игры. Журнал и команды запуска в [README](../../README.md).
- В коммит входят ядро, хост, тесты, wwwroot и документация. SHA сверить через git log -1 --oneline.
- Принятые решения — ADR-023. [Результаты](../CURRENT_STATE.md) относятся только к этой ветке.

## Проверки перед коммитом

- dotnet test SpaceBattle.sln --configuration Release --filter "FullyQualifiedName~GameExecutorTests|FullyQualifiedName~HttpServerTests|FullyQualifiedName~WorkerSupervisorTests|FullyQualifiedName~ServerSnapshotBuilderTests" --no-restore -m:1 -p:UseSharedCompilation=false -v:q — exit 0, 53/53.
- dotnet format SpaceBattle.sln --verify-no-changes --no-restore — exit 0.
- dotnet build SpaceBattle.sln --configuration Release --no-restore -m:1 -p:UseSharedCompilation=false -v:q — exit 0.
- dotnet test SpaceBattle.sln --configuration Release --no-restore -m:1 --collect "XPlat Code Coverage" --results-directory artifacts/resilience-final — exit 0, 252/252.
- node --check SpaceBattle.Server/wwwroot/monitor.js — синтаксис проверен. В браузере проверены Move, обновление позиции и журнал на 127.0.0.1:5187. Остановка тестового процесса не подтверждена.
- python scripts/check_harness.py и git diff --check — exit 0.

## Следующая интеграция

1. Сверить WorkerHost и GameServerRuntime с №60. Нужен единый источник назначения игр при переносе и аварии. Проверить перенос → замена → сохранение маршрута.
2. Согласовать направление в градусах и ключи состояния с №53. Серверный Move текущей ветки не списывает топливо. Повторить проверку с полноценным агрегатом.
3. Подключить журнал к общему интерфейсу. Два сервера и межсерверная миграция не входили в эту задачу.

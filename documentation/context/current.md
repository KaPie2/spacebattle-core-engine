# Текущая передача контекста

Дата: 12.12.2026. Корень текущего клона.
Ветка: feature/server-recovery. База исправлений: 91c80559cbfdc378df53936ad51209046b92ebec; актуальный HEAD сверять через git log.

## Запрос и границы

- Исправить два замечания ревью: сохранность остатка при отказе замены и закрытие WS при ошибке runtime.
- Не сливать в server_integration/main, не запускать тесты. Последующим запросом пользователь разрешила commit и push исправлений в feature/server-recovery.
- Работа ведётся в указанной папке; другой checkout не создавался.

## Сохранение исходного состояния

- На входе server_integration/b45df96, изменён только documentation/context/current.md.
- Старый handoff сохранён в stash с сообщением `context before recovery review fixes 2026-12-12` (на момент записи stash@{0}). Не применять автоматически поверх нового контекста; остальные stash не тронуты.
- Создана локальная отслеживающая feature/server-recovery от origin/feature/server-recovery; переключение разрешено задачей и выполнено с разрешением на запись .git.
- Прочитаны AGENTS, контекст, карта, server-contracts, solid-review, testing и политика передачи. Ожидаемые исходы и регрессии определены до правки.

## Исправления в публикуемом коммите

- WorkerSupervisor сохраняет извлечённые pending до успешного старта замены; ошибка фабрики/Start не уничтожает единственную копию остатка.
- Runtime публикует новый WorkerHost и увеличивает счётчик замен только после успешного старта. RecoveryFailure сообщает окончательный отказ; admission закрывается.
- ServerApplication наблюдает отказ до shutdown, прерывает result-каналы и инициирует остановку хоста. Ошибка StopAsync не пропускает очистку WS; вторичная ошибка очистки сохраняется вместе с исходной. Сохранение snapshot после ошибки не вызывается.
- ResultChannelRegistry.AbortAll/AbortAsync освобождают резервы, прекращают сессии и ограничивают ожидание. Разрыв канала означает неопределённый исход для клиента, а не успешное выполнение или обещание replay.
- В WorkerSupervisorTests добавлены сценарии ошибки фабрики и запуска с последующей успешной передачей того же остатка.
- В ServerRecoveryHttpTests добавлен лимит замен с ожидающим WS-результатом, обычный/одновременный shutdown, отказ новому приёму, завершение потоков и сохранность прежнего snapshot.
- Teardown HttpServerTests освобождает приложение даже при ошибке Runtime.DisposeAsync.
- Синхронизированы ADR-018, SPEC, CONTRACTS, MAP, ROADMAP, README и [CURRENT_STATE](../CURRENT_STATE.md).

## Проверки

| Команда | Результат |
| --- | --- |
| `dotnet format SpaceBattle.sln --verify-no-changes --no-restore --verbosity minimal` | exit 0 |
| `dotnet build SpaceBattle.sln --configuration Release --no-restore -m:1 -p:UseSharedCompilation=false --verbosity quiet` | exit 0; 10 предупреждений CS9057/nullable, 0 ошибок |
| C# tests / coverage / demo | не запускались по запросу пользователя |
| `python -B scripts/check_harness.py`; `git diff --check` | exit 0; 21 документ, 5 навыков, 0 ошибок; diff просмотрен |

## Неизвестное и продолжение

- Выполнение новых регрессий не подтверждено. Старые 194 passed и покрытие 97,20%/88,25% относятся к предыдущей базе.
- Следующий шаг при разрешении пользователя: целевые WorkerSupervisorTests и HttpServerTests (включая partial recovery/WS), затем полный test/coverage. До разрешения тесты не запускать.
- Исправления подготовлены к commit/push в feature/server-recovery по прямому запросу пользователя. Результат публикации сверять по HEAD и origin/feature/server-recovery; слияние в серверную ветку не разрешено и не выполнялось.
- Схема PR по последнему указанию пользователя: server_integration → main, отдельные фичи → server_integration. Старые цели публикации из удалённого handoff не являются разрешением на действия.

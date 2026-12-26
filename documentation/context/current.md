# Текущая передача контекста

В feature/game-visualization объединены 3ffcaf8 и feature/server-migration (1b9eb82). Для локальной демонстрации оба узла используют GameServer.FollowHeading и Migration:LocalMonitor. Компоненты скорости округляются в ConfiguredGameFactory.AlongHeading.

## Запрос и результат

Монитор запускает перенос выбранной игры и при Completed открывает её на целевом сервере. Подключены пауза одной игры, снимок Ship, HTTP, приём, смена маршрута и сверка. [ADR-025](../../DECISIONS.md) фиксирует границы. Начать чтение с [карты](../PROJECT_MAP.md) и [ServerMigrationService](../../SpaceBattle.Server/Migration/ServerMigrationService.cs).

## Проверки и продолжение

Release с отдельным OutDir — 347 тестов прошли, dotnet format --no-restore --verify-no-changes прошёл. В двух процессах через HTTP проверен перенос A → B с позицией [2,2], курсом 45° и топливом 99, затем Rotate и Move на B и возврат на A с [2,5], 90° и 98. [Инструкция для демонстрации](../../README.md) и [статусы](../CONTRACTS.md) описывают перенос и действия при Indeterminate.

Для репетиции запустить два узла с разными gameId. До остановки сверить незавершённые экспорты. Долговечный журнал операций и восстановление пересылки после перезапуска остаются отдельной задачей.

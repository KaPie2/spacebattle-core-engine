# Текущая передача контекста

На базе `ed27e33` добавлены [игровое поле](../../SpaceBattle.Server/wwwroot/monitor.html), управление кораблями в реальном времени и выполнение программы команд. Отображаются курс, траектория, топливо и здоровье. Реализованы стрельба, урон при столкновениях и завершение игры. Добавлен запуск двух серверов по HTTPS в конфигурации LaptopDemo.

До старта игры [редактор](../../SpaceBattle.Server/wwwroot/monitor.js) отправляет правила на проверку через `POST /games/{id}/rules/validate`. [Обработчик](../../SpaceBattle.Server/Http/GameModeEndpoints.cs) проверяет наличие локальной игры и передаёт текст в [GameModeState](../../SpaceBattle.Server/Modes/GameModeState.cs).

В Release прошли 354 теста, включая [правила и команды](../../SpaceBattle.Lib.Tests/Server/RulesAndCommandsTests.cs) и [перенос между процессами](../../SpaceBattle.Lib.Tests/Server/RemoteTransferProcessTests.cs). Проверены форматирование и синтаксис monitor.js.

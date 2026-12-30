# Текущая передача контекста

PR №61, feature/server-resilience. Поверх main a1d7552 (№60 и №53) использована совместная реализация из integration/final-demo f0cec57. Проверены сохранение корабля и фактического владельца, восстановление после переноса и замена воркера при сбое источника или цели. См. [TransferRecoveryTests](../../SpaceBattle.Lib.Tests/Server/TransferRecoveryTests.cs) и [контракты](../CONTRACTS.md).

В изолированной сборке Release прошли 320 тестов с XPlat Code Coverage, сборка и dotnet format --verify-no-changes. Следующий этап после слияния №61 — сверить базу №62 с main. Межсерверный перенос проверяется отдельно.

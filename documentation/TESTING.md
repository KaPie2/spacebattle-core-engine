# Проверки SpaceBattle

Текущий результат и среда — [CURRENT_STATE.md](CURRENT_STATE.md). Требования — ЯД/АР и НФ-01/02 [спецификации](PROJECT_SPEC.md). Для изменения поведения выполняются целевые проверки и полная последовательность; для чистых документов — проверка харнесса, ссылок и diff.

## Команды из корня

```powershell
dotnet test SpaceBattle.sln --configuration Release --filter "FullyQualifiedName~GameWorkerTests"
dotnet format SpaceBattle.sln --verify-no-changes
dotnet build SpaceBattle.sln --configuration Release
dotnet test SpaceBattle.sln --configuration Release --collect "XPlat Code Coverage" --results-directory artifacts/test-results
python scripts/check_harness.py
python -m unittest discover -s scripts/tests
```

Фильтр заменить на затронутый класс/namespace, а не запускать один и тот же пример для всех задач. `--no-restore` допустим после успешного restore без изменения пакетов. `--no-build` допустим лишь при актуальной сборке той же конфигурации. Не выдавать skipped за passed.

Последний запуск создаёт каталог с GUID; выбери **конкретный Cobertura XML этого запуска**, а не смешивай отчёты прошлых запусков:

```powershell
python scripts/check_coverage.py artifacts/test-results/<run-id>/coverage.cobertura.xml
```

Угловые скобки в примере нужно заменить реальным GUID. Python 3 со стандартной библиотекой достаточен для скриптов. При работе в Codex используй доступный bundled Python; глобальные пакеты устанавливать не требуется.

## Что проверять по подсистемам

| Подсистема | Минимальная полезная проверка |
| --- | --- |
| Move/Rotate/Geometry | Точное новое значение, unreadable/unwritable, размерности, null/invalid по контракту, equality/hash, стабильность исходного значения |
| Macro | Порядок и прекращение после исключения. Rollback только если действительно введён транзакционный контракт |
| IoC/scopes | Init, дочерний scope, ключ и тип результата, отсутствующая регистрация, отсутствие утечки в root, restore previous на успехе/ошибке |
| Router/retry | Точный/base/interface маршрут, fallback, два scopes, первый и повторный сбой с ограниченным завершением |
| Codegen | Компиляция + выполнение getter/setter/custom strategy, наследование, scope-resolve, неподдержанные сигнатуры, граница переиспользования фабрики |
| Worker/scheduler | Порядок игр, отсутствие дублей/голодания, fake time на границе команд, batch inbox, full/recovery, owner thread |
| Приём/будущая сеть | Invalid/unknown/full/stopped/stale по выбранной политике; общий HTTP/WS путь; Accepted до результата; не менять состояние в endpoint |
| Lifecycle | Отказ новому входу, принятый остаток по политике, ошибка реакции, завершение всех фоновых потоков |
| Snapshot/transfer | Согласованный срез, неверная версия, восстановление и следующая команда; один владелец, late/full/reverse/opposite transfer, неопределённый timeout |

## Изоляция

В unit-тестах моки внешних receiver/transport/storage/logger. Для теста самой очереди/потока нужна реальная граница. Интеграционные тесты будущего HTTP/WebSocket-хоста проверяют транспорт отдельно, без зависимости от внешней сети или БД.

App.Scopes использует контекст потока: не предполагай перенос через await. Инициализируй и очищай scope в том же потоке; предыдущий scope восстанавливай finally. Не отключай весь parallel test run ради сокрытия глобальных регистраций. Потоки всегда останавливаются/ожидаются в finally; ожидания теста ограничены. ManualClock в GameWorkerTests — образец управляемого времени. Thread.Sleep не является доказательством порядка.

Важно: имеющийся тест GameWorker использует строку `activeScope`, а GameThreadIntegration проверяет свой сценарий. Это не заменяет прямые тесты GameScopeFactory и интеграцию реальных scopes на каждой игре воркера.

## Quality gate

Сохраняемый порог S3/S4 — **line >90% и branch >90%**. Локальный `check_coverage.py` читает счётчики Cobertura без округления, возвращает 1 при любом непройденном пороге и 2 при невалидном отчёте. Область оценки — весь переданный отчёт; исключения/сужение области не вводятся молча.

Текущий workflow в `.github/workflows/ci.yml` печатает результат line-проверки, но не делает `exit 1`, теряет дробную часть и не проверяет branch. Это долг К2, не доказанный CI gate. Локальный checker намеренно **падает** на текущем branch 87,80%; добавление checker не делает исходный CI исправленным.

Не снижать порог, не исключать сложные файлы и не добавлять тесты, зеркалящие строки реализации, ради процента. Найди реально незащищённое поведение. Результат проверки указывать с командой, SHA/датой, exit code и пределом доказательства.

## Документы и навыки

`check_harness.py` проверяет обязательные entrypoints, локальные Markdown-ссылки (без интернета), каталог навыков и SHA-256 двух PDF. Это не semantic review и не доказательство SOLID. `scripts/tests` проверяет отказ на сломанной ссылке/источнике и границы coverage checker. При доступном skill-creator дополнительно применить его `quick_validate.py` к каждому `skills/*`; этот внешний инструмент не обязателен для клона.

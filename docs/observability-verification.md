# Проверка плана 06 — 2 декабря 2026

Код и конфигурация телеметрии реализованы. Полная эксплуатационная приёмка плана
не завершена: поступление данных в ELK/Jaeger и аварийные сценарии ниже пока
не подтверждены. Чекбоксы сквозной проверки в плане оставлены открытыми.

## Исправление состава поставки

В исправление включены отсутствовавшие в Git библиотека телеметрии, тесты,
конфигурация Compose/Kubernetes, RabbitMQ plugins и документация.
В `.dockerignore` всех трёх backend разрешена `HabitTracker.Observability`.
Также включены существующие исходники `DevelopmentFeatures`, расширенных
расписаний, snooze, `ReminderCalendar` и `UserFeatures.jsx`, на которые уже
ссылается закоммиченный код. До их включения чистая сборка завершалась CS0246.

Снимок подготовлен через `git write-tree` и `git archive`, без копирования
остальных неотслеживаемых файлов рабочей папки. В нём прошли сборка всех проектов
решения и 110 тестов с `Category!=Integration`: WebAPI 54, Notifications 22,
Worker 24, Observability 10. Число отличается от 122 в предыдущем запуске,
поскольку в рабочей папке есть дополнительные неотслеживаемые тесты другого
этапа. Kustomize и Compose config также прошли из этого снимка. Docker Compose собрал все четыре образа: WebAPI, Worker, Notifications, frontend. В каждом backend-образе проверено наличие `/app/HabitTracker.Observability.dll`. Проверка `dotnet format --verify-no-changes` для добавляемых C#-файлов завершилась с кодом 0.

При предыдущей диагностике на реальных Collector 0.120.0 и Jaeger 1.65.0
подтверждены OTLP HTTP приём, экспорт и очистка exception event attributes.
Trace `a588e0bec7334e82915fef3be27cd9c6` сохранила тип `VerificationException`,
маркер `PLAN06_COLLECTOR_SECRET_MARKER` из message/stacktrace отсутствовал.
Это проверка маршрута Collector → Jaeger. Полная цепочка WebAPI → Worker →
Notifications, ELK и сценарии отказа зависимостей всё ещё требуют приёмки.
## Исправления после ревью

- `X-Correlation-ID` восстанавливается через `Response.OnStarting`, включая
  ответ 500 после очистки заголовков обработчиком исключений. Регрессионный
  тест воспроизвёл ошибку до исправления и проходит после исправления.
- Pending gauge обновляет отдельный hosted service. Подсчёт ограничен двумя
  секундами на клиенте и через MongoDB `maxTime`. Ошибка подсчёта и зависшее
  ожидание покрыты тестами и не задерживают цикл исполнения заданий.
- Kubernetes использует DNS discovery через три headless monitoring Services
  с `publishNotReadyAddresses`. По каждому pod формируется отдельный target.
  Compose сохраняет собственную конфигурацию scrape.
- CI явно запускает `HabitTracker.Observability.Tests` и сохраняет TRX.
- Форматирование изменённых C#-файлов приведено к правилам `dotnet format`.

После исправлений команда `dotnet test Auth/WebApplication1.sln -c Release
--no-restore -m:1 --disable-build-servers --filter 'Category!=Integration'`
прошла полностью. WebAPI 57, Notifications 22, Worker 33, Observability 10,
всего 122 теста, ошибок и пропусков нет. Проверены обе конфигурации Prometheus
через promtool, Kustomize render и наличие шага тестов в CI workflow.
Runtime-проверка обнаружения pod в k3s и прежние сквозные ограничения остаются
отдельным этапом приёмки.

## Подтверждено

- Сборка всего `Auth/WebApplication1.sln`, Release: 0 ошибок, 0 предупреждений.
  Для обхода блокировок DLL параллельными тестами использовался отдельный
  `OutputPath` в `%TEMP%/kontur-observability-build`.
- `HabitTracker.Observability.Tests`: 10/10. UUID отсутствующий/валидный/невалидный/
  пустой/множественный; единый ID ответа и контекста; секреты в свойствах и
  exception message не попадают в JSON; HTTP query/ID не попадают в labels;
  очистка span attributes/status description. Реальный scrape TestServer подтвердил
  имена HTTP, outbox, pending gauge и суффиксы Worker instruments, а также
  `http_route` и `http_response_status_code`.
- `HabitTracker.Worker.Tests`, `Category!=Integration`: 33/33. Включены отдельная
  trace с link, ограниченные labels и продолжение producer trace при outbox publish.
- `HabitTracker.Notifications.Tests`, `Category!=Integration`: 22/22. Включены
  связность SignalR span, диагностические поля события и их отсутствие в REST DTO.
- `BackEnd.Tests` в общем запуске: 57 пройдено, 33 пропущено без `KONTUR_TEST_*`.
  Это не полноценная проверка HTTP с MongoDB.
- `promtool check config`: конфигурация и три правила корректны.
- Compose `config --quiet`, оба Kustomize render, YAML/JSON parsing,
  `git diff --check`: успешно.
- Независимое ревью: исправлены разрыв trace при outbox dispatch, события
  исключений, длительность в Information logs и регистр JSON-полей.

Повтор unit-проверок из корня:

```powershell
dotnet build Auth/WebApplication1.sln -c Release
dotnet test Auth/HabitTracker.Observability.Tests -c Release
dotnet test Auth/HabitTracker.Worker.Tests -c Release --filter 'Category!=Integration'
dotnet test Auth/HabitTracker.Notifications.Tests -c Release --filter 'Category!=Integration'
```

## Граница удаления секретов

Приложение использует разрешённый набор свойств для JSON stdout; exception
пишется как тип и `Exception.StackTrace`, без message/inner exception. HTTP
framework access logs с query string подавлены. Reverse proxy уже отключает
access/error logs Hub. MongoDB command spans содержат только имя операции,
без BSON, database name, адресов и connection string.

`SafeTraceProcessor` удаляет небезопасные span attributes и status description.
В .NET 8 атрибуты ActivityEvent доступны только для чтения: их удаляет обязательный
`transform/privacy` в Collector **перед Jaeger**. Для событий остаётся только
`exception.type`; `exception.message` и `exception.stacktrace` (часто содержащий
`Exception.ToString()` вместе с message) удаляются. Поэтому backend должен
экспортировать traces через предоставленный Collector, а не напрямую в Jaeger.
Нативная проверка новой transform-конфигурации и тест секрет-маркера через
реальный Collector остаются обязательными перед эксплуатационной приёмкой.

## Не подтверждено и причины

- Общий `dotnet test Auth/WebApplication1.sln -c Release` не зелёный:
  Notifications 12 integration tests завершились ошибкой отсутствия
  `KONTUR_TEST_RABBIT_URI`/тестовых зависимостей. Worker был прерван при ожидании
  инфраструктуры. Полный запуск нельзя выдавать за успешный.
- Отдельный Worker integration запуск ExecutionTests/ExpiredOwnerCannotCompleteTests:
  17 ошибок при `WorkerInfrastructureFixture.InitializeAsync`, строка 35,
  MongoDB Testcontainers startup timeout около 92 секунд; сценарии не исполнялись.
  Новые integration assertions на pending/backoff, reclaim lease, сохранённый
  execution context и результат без sampling компилируются, но требуют запуска.
- Изолированный Compose проект `kontur-observability-tests` не получил готовую
  MongoDB за 180 секунд: healthcheck превышал timeout. Его контейнеры остановлены.
- Запуск полного изолированного профиля остановился на загрузке образов:
  TLS handshake timeout/EOF и containerd `lease does not exist`/rename errors.
  Поэтому не выполнены штатные валидаторы Filebeat, Logstash, Collector;
  не проверено поступление логов, метрик RabbitMQ и трасс в реальные хранилища.
- Не выполнены остановка брокера с ростом outbox >300 секунд, восстановление,
  poison message/error queue, остановка MongoDB при успешном liveness,
  сверка traceId в реальном браузере и поиск секрет-маркера во всём стеке.

Для завершения: восстановить Docker/доступ к registry, запустить изолированный
стенд и пройти раздел «Воспроизводимая проверка» в `docs/observability.md`.
Фактические RabbitMQ queue labels и PromQL нужно сверить с его `/metrics/detailed`.
Существующие пользовательские контейнеры и базы при проверке не останавливались.
Первичная проверка выполнялась до фиксации новых файлов в Git.

Имена integration-тестов Notifications, завершившихся ошибкой в общем запуске:

- `HabitTracker.Notifications.Tests.NotificationRepositoryCompatibilityTests.StartupRepairsOnlyExplicitNullExtensionsOnLegacyKindsAndIsIdempotent`
- `HabitTracker.Notifications.Tests.NotificationRepositoryCompatibilityTests.StoreV2RetainsListAndOriginalIdentity`
- `HabitTracker.Notifications.Tests.NotificationsIntegrationTests.DailyListsReachSignalRAndSnoozeEndpointIsOwnerScopedAndIdempotent`
- `HabitTracker.Notifications.Tests.NotificationsIntegrationTests.HistoryPaginatesByTimeAndIdAndReadIsOwnerScopedAndIdempotent`
- `HabitTracker.Notifications.Tests.NotificationsIntegrationTests.JwtProtectsRestAndWebSocketAndHubRoutesToAllConnectionsOfTheOwner`
- `HabitTracker.Notifications.Tests.NotificationsIntegrationTests.QueueKeepsOfflineMessagesRetriesHubFailureAndReplaysFromErrorQueue`
- `HabitTracker.Notifications.Tests.NotificationsIntegrationTests.SummaryAndReminder_AreDeliveredAndRemainInHistoryAfterRestart`
- `HabitTracker.Notifications.Tests.NotificationsIntegrationTests.UnavailableMongoKeepsProcessLiveAndExhaustsTheRetryPolicy`
- `HabitTracker.Notifications.Tests.SnoozeTests.ConcurrentRequestsPersistOneDeadlineAndOutboxEvent`
- `HabitTracker.Notifications.Tests.SnoozeTests.OutboxFailureRollsBackDeadlineAndOldDateIsRejected`

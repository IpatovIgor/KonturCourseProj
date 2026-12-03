# Техническая приёмка Habit Tracker

Проверка от 2 декабря 2026 года. Основа — ветка `sprint4`, коммит `1140360`. Доработки подготовлены в ветке `codex/course-acceptance`. Требования взяты из регламента «Бэкенд от Контура», страницы 5–7.

## Изменения для приёмки

- Добавлены модульные тесты правил исполнения Worker, lease, обновления расписаний, ревизий календаря, повторного напоминания, outbox, сохранения уведомлений, пауз, статистики и записи привычек. Драйвер MongoDB подменяется Moq. Проверка реальных запросов и отката транзакций выполняется отдельными integration-тестами.
- Исходные фильтры `Auth/coverage.runsettings` сохранены. Порог строго выше 60% включён непосредственно в CI для всех PR.
- В тесте повторной доставки проверяются стабильные `eventId`, `notificationId`, `correlationId` и транспортный MessageId. Тест трассировки проверяет отдельную trace исполнения с ActivityLink и исходным tracestate в link. Outbox продолжает trace исполнения.
- Корневой README содержит актуальную топологию RabbitMQ и правила retry/error/skipped.

## Воспроизведение

Подтверждённые результаты локального прогона 2 декабря 2026 года:

| Проверка | Результат |
|---|---|
| Unit WebAPI / Notifications / Worker / Observability | 78 / 29 / 67 / 10, всего 184, ошибок и пропусков нет |
| Unit line coverage по исходным фильтрам | 1847 / 2817 строк, 65,57% |
| Integration WebAPI / Notifications / Worker | 37 / 12 / 40, всего 89, ошибок и пропусков нет |
| Проверка TRX и порога покрытия | `check-ci-results.py --enforce-coverage` завершился с кодом 0 |
| Frontend | 37 тестов и lint прошли, включая семь регрессионных проверок smoke; тесты выполнены с `--no-file-parallelism`. Production build проверен при исходной приёмке |
| C# formatting изменённых файлов | `--verify-no-changes` прошёл |
| Локальный smoke | Все десять сценариев прошли, включая подавление напоминания после отметки и числа ежедневной сводки |
| Docker | Все четыре образа собраны штатными Dockerfile; локальные WebAPI, Notifications, Worker и frontend обновлены и готовы |
| Prometheus | Все пять targets UP; подтверждены HTTP duration, job duration, pending gauge и глубина очередей |
| Jaeger | Сохранена цепочка WebAPI → RabbitMQ → Worker → MongoDB и связанная trace исполнения с отправкой SignalR |
| Конфигурации | Обе конфигурации Prometheus прошли promtool, оба Filebeat config прошли `test config`, Kustomize observability собирается |

Первый интеграционный запуск до готовности тестового replica set завершился `MongoNotPrimaryException`. После подтверждения primary WebAPI и Notifications прошли повторно. Инициализация MongoDB для Worker превышала прежний лимит 90 секунд; лимит увеличен до пяти минут, все 40 integration-тестов прошли. Первый параллельный запуск frontend под нагрузкой загрузки образов превысил тайм-аут двух тестов; последовательный повтор прошёл полностью. В момент первичного scrape старые backend-образы возвращали 404 на `/metrics`; после штатной пересборки и обновления локального стенда все targets UP.

## Примеры телеметрии

В Jaeger trace `3cebdd5506cd0343461036362f38681c` содержит `worker.job`, внутренний HTTP-запрос проверки привычки, `mongo.command`, запись outbox, публикацию `notification-ready-v1`, consumer Notifications и `signalr.NotificationReceived`. У `worker.job` есть FOLLOWS_FROM на trace расписания `45712e36c126f47f3909d5dfbd7ea138`. В браузерном событии smoke получил тот же traceId и correlationId `4265b7ff-09a4-499c-a47d-0b656de976bf`. Trace сводки `e40158774aa37ba921d228e918ae4eb0` также содержит все три сервиса и отправку SignalR. [Пример трассы локального стенда](http://127.0.0.1:16686/trace/3cebdd5506cd0343461036362f38681c)

Снимок Prometheus около 18:23 по Екатеринбургу: `max(tasks_pending_total) = 1`, `sum(worker_job_duration_seconds_count) = 4`, `sum(http_server_request_duration_seconds_count) = 308`, `sum(rabbitmq_detailed_queue_messages_ready) = 0`. Значения зависят от текущего трафика. Реальная проверка выявила переименование pending gauge при согласовании OpenMetrics. Обе backend scrape-конфигурации закреплены на `PrometheusText0.0.4`; после перезапуска Prometheus запрос `tasks_pending_total` возвращает ряд. JSON stdout содержит `service`, `correlationId` и `traceId`.

## Неподтверждённая часть

ELK оставлен неподтверждённым по решению владельца. Повторные загрузки Elasticsearch завершились ошибкой Docker Desktop containerd при сохранении слоя `23c6ab89…`: `commit failed: rename … no such file or directory`. Filebeat загружен, оба его config прошли валидацию. Поступление документов через Logstash в Elasticsearch и поиск в Kibana не проверены. Перезапуск Docker Desktop отклонён владельцем, поскольку он прервал бы работу других контейнеров. Публичный релиз и результаты будущего CI/CD будут проверены после PR владельца.

Из корня репозитория запустите отдельную инфраструктуру по `docs/webapi-testing.md`. Укажите все `KONTUR_TEST_*`. Для проверки bootstrap с собственным именем Compose-проекта задайте также `COMPOSE_PROJECT_NAME`.

```powershell
dotnet build Auth/WebApplication1.sln -c Release -m:1 -p:RunAnalyzersDuringBuild=true

foreach ($project in @('BackEnd.Tests', 'HabitTracker.Notifications.Tests', 'HabitTracker.Worker.Tests')) {
    dotnet test "Auth/$project" -c Release --no-build --filter 'Category!=Integration' --settings Auth/coverage.runsettings --collect 'XPlat Code Coverage' --logger 'trx;LogFileName=tests.trx' --results-directory "ci-results/unit/$project"
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed for $project" }
    dotnet test "Auth/$project" -c Release --no-build --filter 'Category=Integration' --logger 'trx;LogFileName=tests.trx' --results-directory "ci-results/integration/$project"
    if ($LASTEXITCODE -ne 0) { throw "Integration tests failed for $project" }
}
dotnet test Auth/HabitTracker.Observability.Tests -c Release --no-build
python scripts/check-ci-results.py ci-results --enforce-coverage
```

Форматирование проверяется командой `dotnet format Auth/WebApplication1.sln --verify-no-changes --no-restore --include <изменённые C#-файлы>`. Frontend проверяется через `npm ci`, `npm test`, `npm run lint`, `npm run build` из `habit-frontend`.

Локальная сквозная проверка `node habit-frontend/scripts/smoke-release.mjs http://127.0.0.1:8080/` создаёт два тестовых аккаунта и проверяет все десять сценариев внутренней матрицы. В неё входят JWT, CRUD, повторные отметка и отмена, история, статистика, архивирование, изоляция пользователей, настройка и доставка напоминания, подавление напоминания выполненной привычки, ежедневная сводка и офлайн-восстановление. Тестовые привычки архивируются, сводка выключается. Тестовые аккаунты сохраняются с адресами `ci-…@example.test`.

После ревью smoke учитывает границу локального дня. При переносе ближайшего безопасного времени за полночь подготовка напоминания ждёт наступления этого дня, затем перечитывает дату аккаунта для отметки и сводки. CRUD-проверки используют дату создания привычки и допускают переход невыполненного дня из pending в missed. Hub остаётся подключённым до конца окна доставки: проверяются ровно одно напоминание и отсутствие отправки выполненной привычки. Повтор с тем же ID также считается лишней доставкой.

## Стенд и эксплуатационная проверка

Облачный адрес — `https://habit-tracker.duckdns.org/`. Историческая успешная выкладка `main` относится к `2a0401d`. Для новой ветки владелец создаёт PR и выполняет выкладку. После неё сюда следует добавить итоговый SHA, URL запуска CI/CD и результаты проверки этого релиза.

Матрица десяти пользовательских сценариев находится в `plan/07-ci-cd-and-acceptance.md`. Для опубликованного релиза запустите тот же smoke через публичный HTTPS-адрес и сохраните его результат вместе с SHA.

В `docs/observability.md` описаны JSON stdout → Filebeat → Logstash → Elasticsearch, метрики, Collector → Jaeger и команды воспроизведения. Полная приёмка требует документов в Elasticsearch, targets UP в Prometheus, метрик HTTP/очередей/заданий и связанных traces Worker/MongoDB/SignalR. Для аварийных сценариев используйте изолированный стенд. Проверьте два Worker, истечение lease, восстановление outbox после недоступности брокера, poison message и `_error`, readiness при недоступности MongoDB.

Индексы WebAPI и запросы описаны в `docs/database.md`, индексы jobs и расписаний — в `plan/02-worker.md`, индексы outbox — в `plan/README.md`. Сохранение пользователя, задания и события подтверждается моделями и интеграционными тестами.

## Подготовка сдачи

- В настройках GitHub сделать статус `webapi` обязательным для слияния в `main`. Эта настройка хранится в GitHub, отдельно от workflow.
- При проверке публичного GitHub API 2 декабря 2026 года у `main` получено `protected=false`. Изменение защиты требует административного доступа к репозиторию; подключённого GitHub-сеанса с таким доступом в текущей сессии нет.
- После выкладки приложить результаты всех десяти сценариев для опубликованного SHA.
- Для телеметрии записать correlationId, идентификаторы связанных traces, запросы Prometheus и пример результата поиска в ELK.
- Команде указать участников, распределение ролей и вклад. Сроки сдачи и факт устной защиты подтверждаются преподавателем.

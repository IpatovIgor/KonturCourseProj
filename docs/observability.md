# Наблюдаемость Habit Tracker

Общий модуль `Auth/HabitTracker.Observability` подключён к `webapi`, `worker`,
`notifications`: JSON stdout, корреляция UUID, Prometheus `/metrics`, W3C tracing
и OTLP gRPC. Идентификаторы запросов и заданий допускаются в логах и span,
но не в labels метрик. Имена сервисов в stdout и scrape labels одинаковые.

## Локальный запуск

Настройте существующие секреты `.env` согласно инструкции развёртывания.
Не публикуйте вывод `docker compose config`: он содержит подставленные секреты.
Безопасная проверка синтаксиса: `docker compose --profile observability config --quiet`.

```powershell
docker compose --profile observability up -d --build --wait --wait-timeout 300
```

Стек закреплён по версиям: Elasticsearch, Logstash, Kibana и Filebeat **8.17.10**,
Prometheus **v3.15.1**, Collector Contrib **0.120.0**, Jaeger all-in-one **1.65.0**.
Логи идут stdout → Docker json-file → Filebeat → Beats TCP 5044 → Logstash
JSON parser → Elasticsearch `habit-tracker-logs-YYYY.MM.dd` → Kibana.
Backend использует json-file с ротацией 3 × 10 MiB. Filebeat читает файлы
Linux Docker Engine `/var/lib/docker/containers`; Docker Desktop должен
предоставлять этот путь внутри Linux VM. Для удалённого или rootless Engine
путь нужно адаптировать к его `DockerRootDir`. Docker socket не монтируется.

Доступ с локальной машины: [Kibana](http://localhost:5601),
[Prometheus](http://localhost:9090), [Jaeger](http://localhost:16686).
Elasticsearch, Logstash, Collector и RabbitMQ metrics не публикуют host ports.
Приложения отправляют OTLP на `http://otel-collector:4317`; без профиля
экспортёр не доставляет spans. Для учебного стенда sampling составляет 100%.
Профиль требует примерно 4 GiB свободной памяти; Elasticsearch на Linux
может потребовать `vm.max_map_count=262144` на Docker host.

## Хранение и Kubernetes

`elasticsearch-setup` идемпотентно создаёт ILM policy `habit-tracker-logs-7d`
и index template **до** запуска Logstash. ILM удаляет каждый дневной индекс
через семь дней с момента создания; удаление асинхронно, с периодом проверки
ILM, а возраст отдельных событий внутри дневного индекса отличается до суток.
Это retention индексов, а не мгновенное удаление каждой записи ровно через
168 часов. Prometheus TSDB хранится 7d, Badger Jaeger имеет TTL 168h.
Compose использует отдельные volumes; `down` их сохраняет.

В Kubernetes сначала применяются существующие infra и backend releases,
затем необязательный стек:

```powershell
kubectl kustomize deploy/k8s/infra > $env:TEMP/habit-infra.yaml
kubectl kustomize deploy/k8s/observability > $env:TEMP/habit-observability.yaml
# После проверки полученных manifests, в своём кластере:
kubectl apply -k deploy/k8s/infra
kubectl apply -k deploy/k8s/observability
kubectl -n habit-tracker rollout restart deployment/webapi deployment/worker deployment/notifications statefulset/rabbitmq
kubectl -n habit-tracker port-forward service/kibana 5601:5601
# В отдельных терминалах:
kubectl -n habit-tracker port-forward service/prometheus 9090:9090
kubectl -n habit-tracker port-forward service/jaeger 16686:16686
```

Elasticsearch имеет PVC 10Gi, Prometheus 5Gi, Jaeger 5Gi (`local-path`,
как у существующих infra; измените StorageClass для другого кластера).
Filebeat DaemonSet читает `/var/log/containers/*_habit-tracker_{service}-*.log`
для трёх конкретных containers, монтирует `/var/log` read-only и сохраняет
registry на каждом узле. ServiceAccount token, Kubernetes API и Docker socket
ему не нужны. Нужен доступ к node logs; Pod Security restricted policy
потребует отдельного разрешения для hostPath/root DaemonSet.
Logstash initContainer устанавливает retention до открытия Beats input.
NetworkPolicy разрешает только DNS, scrape Prometheus → backend/Rabbit,
backend → Collector → Jaeger, Filebeat → Logstash → Elasticsearch и
Kibana → Elasticsearch. Dashboards доступны через port-forward, Ingress нет.
Обновлённый backend-config задаёт OTLP endpoint; RabbitMQ ConfigMap включает
management и prometheus plugins. При изменении config требуется rollout.
В Kubernetes используется `prometheus-kubernetes.yml`. DNS discovery опрашивает
headless Services `webapi-metrics`, `worker-metrics`, `notifications-metrics`
с `publishNotReadyAddresses: true`. Каждый pod имеет отдельный target по IP,
включая pod с неуспешной readiness. Compose использует `prometheus.yml`.
Внутренний учебный ELK работает без authentication: наружу его не публикуют.

## Метрики и PromQL

Backend scrape закреплён на `PrometheusText0.0.4` в обеих конфигурациях. Текущий .NET exporter при ответе OpenMetrics переименовывает gauge `tasks_pending_total` в `tasks_pending`. Явный протокол сохраняет имя из контракта и запросов ниже. [Настройка протокола scrape](https://prometheus.io/docs/prometheus/latest/configuration/configuration/#scrape_config)

| Prometheus name | Тип и назначение |
|---|---|
| `tasks_pending_total` | Gauge всех pending jobs, включая будущие backoff |
| `worker_job_duration_seconds` | Histogram длительности попытки, `kind`, `result` |
| `worker_job_http_retries_total` | Counter временных HTTP-сбоев |
| `worker_job_lease_expired_total` | Counter повторных захватов истёкшего lease |
| `worker_job_delay_seconds` | Histogram `max(0, start - dueAtUtc)` |
| `outbox_oldest_unpublished_age_seconds` | Gauge возраста старейшей неопубликованной записи, 0 при пустом outbox |
| `http_server_request_duration_seconds` | ASP.NET Core histogram, `http_route`, `http_response_status_code` |
| `rabbitmq_detailed_queue_messages_ready` | Gauge готовых сообщений, labels `vhost`, `queue` |
| `rabbitmq_detailed_queue_messages_unacked` | Gauge неподтверждённых сообщений |
| `rabbitmq_detailed_queue_messages` | Gauge суммы ready + unacked |

Outbox instrument `outbox.oldest.unpublished.age` с единицей `s` преобразует
Prometheus exporter. Worker instruments используют явные имена без удвоения
unit/counter suffix. `service` добавляет scrape config, а не произвольный ID.
При нескольких Worker одна БД видна в каждой реплике: pending gauge
агрегируется `max`, счётчики попыток — `sum`.
Gauge pending обновляет отдельный `PendingJobsMetricsService` с паузой пять
секунд между попытками. Ожидание подсчёта и MongoDB `maxTime` ограничены двумя
секундами. При сбое сохраняется последнее значение, ошибка записывается в лог.

```promql
# Pending jobs в общем хранилище; реплики не суммировать.
max(tasks_pending_total{service="worker"})

# Доля HTTP 5xx по сервису, при наличии HTTP traffic.
sum by (service) (rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[5m]))
/
sum by (service) (rate(http_server_request_duration_seconds_count[5m]))

# p95 HTTP latency по шаблону route, секунды.
histogram_quantile(0.95, sum by (service, http_route, le) (rate(http_server_request_duration_seconds_bucket[5m])))

# Queue depth; absent error/skipped queues означают отсутствие ряда, не аварию.
rabbitmq_detailed_queue_messages{vhost="habit-tracker",queue=~"(worker-habit-events-v1|notifications-ready-v1)_(error|skipped)"} > 0

# Рост error queues за 5 минут (это gauge; rate counter здесь неверен).
clamp_min(delta(rabbitmq_detailed_queue_messages{vhost="habit-tracker",queue=~".*_error"}[5m]), 0)

# Outbox старше пяти минут.
max by (service) (outbox_oldest_unpublished_age_seconds) > 300

# p95 фактической задержки старта задания.
histogram_quantile(0.95, sum by (kind, le) (rate(worker_job_delay_seconds_bucket[5m])))

# Временные HTTP сбои и повторные захваты lease.
sum(rate(worker_job_http_retries_total[5m]))
sum(rate(worker_job_lease_expired_total[5m]))
```

`rabbitmq_prometheus` отдаёт aggregate `/metrics` отдельно от
`/metrics/detailed?family=queue_coarse_metrics&vhost=habit-tracker`.
У detailed endpoint префикс `rabbitmq_detailed_`; scrape relabel оставляет
только две прикладные очереди и их `_error`/`_skipped`. Labels других vhost
и динамических очередей не накапливаются.
[Документация RabbitMQ](https://www.rabbitmq.com/docs/prometheus).
Alerts в `alerts.yml`: backend scrape down 1m; error/skipped >0 1m;
outbox >300s в течение 1m. Prometheus оценивает правила; для отправки
уведомлений потребуется отдельный Alertmanager. На стенде alert виден в UI.

## Поиск логов и trace

В Kibana создайте data view `habit-tracker-logs-*`, time field `@timestamp`.
Примеры KQL (UUID замените на полученный `X-Correlation-ID`):

```text
correlationId : "11111111-2222-4333-8444-555555555555"
service : "worker" and level : "Error"
traceId : "<trace-id-from-log>"
```

Logstash принимает только JSON c service webapi/worker/notifications,
удаляет исходную container envelope, оставляет разрешённые operational fields.
Приложение редактирует чувствительные данные **до stdout**. Исключения содержат
тип и stack trace, без exception message и MongoDB документов.
`correlationId` связывает HTTP, outbox и consumer, а `traceId` относится к
конкретной Activity. В Jaeger найдите service `webapi`, запрос, publish и consumer.
Отложенная попытка Worker создаёт другую trace с link к контексту расписания;
её traceId ищется в worker logs. `NotificationReceived` может содержать
диагностические correlationId/traceId; REST history их не включает.

## Воспроизводимая проверка

1. Выполните API-запрос с UUID `X-Correlation-ID`, сравните response header,
   WebAPI JSON, outbox event и consumer log. Невалидный/множественный header
   должен заменяться одним новым UUID. Проверьте входящий W3C `traceparent`.
2. Откройте Prometheus `/targets`: все backend pod и два Rabbit targets должны
   быть UP. Через query API проверьте реальные names/labels из таблицы.
   Проверьте ILM: внутри Elasticsearch
   `curl -fsS localhost:9200/habit-tracker-logs-*/_ilm/explain`.
3. Измените напоминание, дождитесь задания и SignalR-события; найдите
   HTTP → publish → consumer, отдельную linked trace Worker, MongoDB save
   и SignalR send. Сравните traceId события с trace в Jaeger.
4. Остановите **свой** RabbitMQ `docker compose stop rabbitmq`, выполните
   изменение API: outbox сохраняется, возраст растёт. Через >6m правило
   OutboxOldestUnpublishedTooOld переходит в firing. Восстановите брокер
   `docker compose start rabbitmq`; outbox должен опустеть.
5. Только на изолированном тестовом vhost отправьте poison message:
   появляется `_error`, detailed queue series и alert через 1m.
6. Остановите **свой** MongoDB: ready возвращает 503, live остаётся 200.
   Восстановите MongoDB. Проверьте секрет-маркер в Authorization и Hub query:
   он не должен присутствовать в stdout, Elasticsearch или trace attributes.

Команды валидаторов (из корня, mounts адаптировать к shell):

```powershell
docker run --rm --entrypoint promtool --mount "type=bind,source=${PWD}/deploy/observability,target=/etc/prometheus,readonly" prom/prometheus:v3.15.1 check config /etc/prometheus/prometheus.yml
docker run --rm --mount "type=bind,source=${PWD}/deploy/observability,target=/configs,readonly" docker.elastic.co/beats/filebeat:8.17.10 test config -c /configs/filebeat.yml --strict.perms=false
docker run --rm --mount "type=bind,source=${PWD}/deploy/observability,target=/configs,readonly" docker.elastic.co/logstash/logstash:8.17.10 --config.test_and_exit -f /configs/logstash.conf
docker run --rm --mount "type=bind,source=${PWD}/deploy/observability,target=/configs,readonly" otel/opentelemetry-collector-contrib:0.120.0 validate --config=/configs/otel-collector.yaml
```

Синтаксические проверки не подтверждают поступление данных. Сквозные сценарии
с остановкой зависимостей, poison message и проверкой browser event требуют
работающего изолированного стенда; их нельзя считать выполненными по одному
успешному build или наличию manifests.

Проверки конфигурации при реализации: `docker compose ... config --quiet`,
`kubectl kustomize` для `infra` и `observability`, разбор YAML/JSON и
`promtool check config` (три alert rules) прошли. Проверки Filebeat, Logstash
и Collector штатными валидаторами, получение документов ELK, spans Jaeger и
сквозная демонстрация не подтверждены этим прогоном: загрузка закреплённых
образов завершилась TLS timeout, unexpected EOF и ошибкой containerd layer
commit. Рабочий пользовательский Compose stack не перезапускался.

Результаты текущей реализации, граница фильтрации ActivityEvent в Collector и оставшиеся проверки: [отчёт проверки](observability-verification.md).

# Habit Tracker

Веб-приложение для отслеживания привычек: пользователь создаёт привычки и расписание, отмечает выполнение и просматривает историю и статистику. Напоминания и ежедневные сводки приходят в браузер в реальном времени.

## Технологии

- **Backend:** .NET 8 / ASP.NET Core, C#
- **Frontend:** React, Vite
- **Данные:** MongoDB с replica set
- **Обмен событиями:** RabbitMQ, MassTransit
- **Уведомления:** SignalR
- **Инфраструктура:** Docker Compose для локального запуска, манифесты Kubernetes в `deploy/k8s`

## Архитектура

В проекте три backend-сервиса и отдельный веб-клиент:

```text
React ── REST/JWT ──▶ WebAPI ──▶ RabbitMQ ──▶ Worker
  ▲                       │                       │
  │                       ▼                       │
  └── SignalR ───── Notifications ◀── RabbitMQ ◀──┘
```

- **WebAPI** обрабатывает регистрацию и вход, привычки, расписания, отметки о выполнении, историю и статистику. События об изменениях записываются через outbox и публикуются в RabbitMQ.
- **Worker** обрабатывает изменения привычек, отслеживает расписание и запускает задания для уведомлений. Перед отправкой он проверяет актуальное состояние привычки через WebAPI.
- **Notifications** сохраняет уведомления и отправляет их в браузер через SignalR. История уведомлений доступна через API, поэтому её можно восстановить после переподключения.
- У каждого backend-сервиса своя база MongoDB. Для локального запуска MongoDB настроена как replica set.

## Порты

В основном Compose-стенде сервисы доступны через общий адрес `http://localhost:8080`. Локальные порты backend-сервисов нужны при запуске их по отдельности.

| Сервис | Адрес или порт |
|---|---|
| Веб-приложение и API через Compose | `http://localhost:8080` |
| WebAPI при отдельном запуске | `http://localhost:5160` |
| Worker при отдельном запуске | `http://localhost:5161` |
| Notifications при отдельном запуске | `http://localhost:5162` |
| Vite dev-сервер | `http://localhost:5173` |
| Kibana, Prometheus, Jaeger в профиле observability | `5601`, `9090`, `16686` |

Регрессионные тесты бэкенда запускаются на отдельной инфраструктуре с MongoDB replica set и RabbitMQ. Для фронтенда из `habit-frontend` выполните `npm ci`, `npm test`, `npm run lint` и `npm run build`.

```sh
cp .env.example .env
```

Заполни в `.env` значения секретов по образцу из `.env.example`, затем запусти проект:

```sh
docker compose up -d --build --wait
docker compose ps
```

После запуска открой `http://localhost:8080`.

Чтобы остановить контейнеры, выполни:

```sh
docker compose down
```

Временные ошибки consumer повторяются через 1, 5 и 15 секунд. После исчерпания попыток сообщение попадает в `<queue>_error`. Ошибки контракта направляются туда сразу. Сообщения без подходящего consumer попадают в `<queue>_skipped`. Outbox повторяет публикацию с сохранением идентификатора события. Worker использует inbox и lease, Notifications сохраняет уведомления по уникальному ID.

## Структура репозитория

```text
KonturCourseProj/
├── Auth/
│   ├── WebApplication1.sln
│   ├── WebApplication1/                       # WebAPI
│   ├── HabitTracker.Worker/                   # планирование и выполнение заданий
│   ├── HabitTracker.Notifications/            # история уведомлений и SignalR
│   ├── HabitTracker.Contracts/                # общие контракты событий
│   ├── HabitTracker.Messaging/                # RabbitMQ и outbox
│   ├── HabitTracker.Observability/            # логи, метрики и трассировка
│   └── *.Tests/                               # тестовые проекты
├── habit-frontend/                            # React/Vite-клиент
├── deploy/
│   ├── k8s/                                   # Kubernetes-манифесты
│   ├── rabbitmq/                              # конфигурация RabbitMQ
│   └── observability/                         # конфигурация телеметрии
├── scripts/                                   # вспомогательные скрипты
├── .github/workflows/                         # CI/CD
├── compose.yaml                               # локальный стенд
├── compose.webapi-tests.yaml                  # инфраструктура для тестов WebAPI
├── .env.example
└── README.md
```

## Где искать код

| Путь | Назначение |
|---|---|
| `Auth/WebApplication1/Program.cs` | запуск WebAPI и регистрация зависимостей |
| `Auth/WebApplication1/Controllers/` | HTTP-маршруты WebAPI |
| `Auth/WebApplication1/Services/` | бизнес-логика WebAPI |
| `Auth/WebApplication1/Data/` | доступ к данным MongoDB |
| `Auth/HabitTracker.Worker/Consumers/` | обработчики событий RabbitMQ |
| `Auth/HabitTracker.Worker/Services/` | планирование и выполнение заданий |
| `Auth/HabitTracker.Notifications/Controllers/` | HTTP-маршруты Notifications |
| `Auth/HabitTracker.Notifications/Consumers/` | обработка событий об уведомлениях |
| `Auth/HabitTracker.Notifications/Hubs/` | SignalR Hub |
| `Auth/HabitTracker.Contracts/` | контракты событий между сервисами |
| `Auth/HabitTracker.Messaging/` | общая логика RabbitMQ и outbox |
| `habit-frontend/src/` | компоненты интерфейса и клиентская логика |
| `deploy/` | конфигурация инфраструктуры |

## События RabbitMQ

Сервисы обмениваются событиями через durable-очереди. Список очередей и exchange задаётся в `deploy/rabbitmq/definitions.json`.

| События | Очередь | Обработчик |
|---|---|---|
| `habit-changed-v1`, `summary-settings-changed-v1` | `worker-habit-events-v1` | Worker |
| `notification-ready-v1` | `notifications-ready-v1` | Notifications |

Для запуска через `dotnet run` передайте `Features__HabitExtensionsEnabled=true` в WebAPI и Notifications. Для облачной выкладки сначала обновите топологию сообщений и все сервисы, затем включите дополнительные функции.
События WebAPI сначала записываются в outbox вместе с изменениями данных, а затем публикуются в RabbitMQ. Это помогает не потерять событие, если брокер временно недоступен.

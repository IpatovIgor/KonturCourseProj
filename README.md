# Habit Tracker

## Участники команды

**Ипатов Игорь, Спирин Андрей, Пацерковский Даниил, Мартемьянова Вера**

## О проекте

Веб-приложение для отслеживания привычек: пользователь создаёт привычки и расписание, отмечает выполнение и просматривает историю и статистику. Напоминания и ежедневные сводки приходят в браузер в реальном времени.

## Развернутое приложение

Приложение развернуто и доступно по ссылке: [Habit Tracker](https://habit-tracker.duckdns.org).

### Тестовый аккаунт (если не хотите заводить свой)

- **Логин:** pawel@mail.com
- **Пароль:** pawel12345

## Технологии

- **Backend:** .NET 8 / ASP.NET Core, C#
- **Frontend:** React, Vite
- **Данные:** MongoDB с replica set
- **Обмен событиями:** RabbitMQ, MassTransit
- **Уведомления:** SignalR
- **Инфраструктура:** Docker, Kubernetes; манифесты развертывания в `deploy/k8s`

## Архитектура

В проекте три backend-сервиса и отдельный веб-клиент:

```mermaid
flowchart LR
    React -->|REST/JWT| WebAPI
    React <-->|REST/JWT и SignalR| Notifications
    WebAPI -->|outbox: привычки и настройки| RabbitMQ
    RabbitMQ -->|worker-habit-events-v1| Worker
    Worker -->|outbox: готовые уведомления| RabbitMQ
    RabbitMQ -->|notifications-ready-v1| Notifications
    Notifications -->|outbox: перенос напоминания| RabbitMQ
```

- **WebAPI** обрабатывает регистрацию и вход, привычки, расписания, отметки о выполнении, историю, статистику и настройки уведомлений. События об изменениях записываются через outbox и публикуются в RabbitMQ.
- **Worker** обрабатывает изменения привычек, настроек уведомлений и часового пояса, а также запросы на перенос напоминаний. Он восстанавливает расписания через внутренний HTTP API WebAPI, планирует задания и проверяет актуальные данные перед формированием уведомления. Завершение задания и запись готового уведомления в outbox выполняются в одной транзакции MongoDB.
- **Notifications** сохраняет уведомления и отправляет их в браузер через SignalR. История и отметки о прочтении доступны через REST API. При переносе напоминания сервис запрашивает часовой пояс пользователя через внутренний HTTP API WebAPI и публикует `ReminderSnoozedV1` через собственный outbox.
- У каждого backend-сервиса своя логическая база в MongoDB: `habit_tracker_auth`, `habit_tracker_worker`, `habit_tracker_notifications`. MongoDB работает в режиме replica set для поддержки транзакций.

### Надёжность обработки событий

- **Повторы обработки:** Worker выполняет повторные попытки через 1, 5 и 15 секунд, кроме ошибок валидации `InvalidScheduleException`. Notifications использует те же интервалы для `MongoException`, `TimeoutException` и `NotificationDeliveryException`.
- **Ошибки:** после исчерпания повторов или при ошибке, не подлежащей повтору, сообщение попадает в `<queue>_error`. Сообщения без подходящего consumer попадают в `<queue>_skipped`.
- **Outbox:** WebAPI, Worker и Notifications сохраняют исходящие события вместе с изменениями данных в транзакции MongoDB. Общий `OutboxPublisher` повторяет публикацию при сбое с сохранением идентификатора события.
- **Защита от повторной обработки:** Worker использует inbox для событий расписания и lease для захвата заданий; Notifications сохраняет уведомление по уникальному ID. Повторная доставка через SignalR возможна, например при повторе обработки после сбоя отправки.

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
│   ├── BackEnd.Tests/                         # тесты WebAPI и общих правил
│   ├── HabitTracker.Worker.Tests/             # тесты Worker
│   ├── HabitTracker.Notifications.Tests/      # тесты Notifications
│   └── HabitTracker.Observability.Tests/      # тесты телеметрии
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

| Путь                                           | Назначение                                                          |
| ---------------------------------------------- | ------------------------------------------------------------------- |
| `Auth/WebApplication1/Program.cs`              | запуск WebAPI и регистрация зависимостей                            |
| `Auth/WebApplication1/Controllers/`            | HTTP-маршруты WebAPI                                                |
| `Auth/WebApplication1/Services/`               | бизнес-логика WebAPI                                                |
| `Auth/WebApplication1/Data/`                   | доступ к данным MongoDB                                             |
| `Auth/HabitTracker.Worker/Consumers/`          | обработчики событий RabbitMQ                                        |
| `Auth/HabitTracker.Worker/Services/`           | планирование и выполнение заданий                                   |
| `Auth/HabitTracker.Worker/Scheduling/`         | расчёт расписаний                                                   |
| `Auth/HabitTracker.Worker/Data/`               | расписания, inbox, задания и lease в MongoDB                        |
| `Auth/HabitTracker.Worker/Clients/`            | клиент внутреннего HTTP API WebAPI                                  |
| `Auth/HabitTracker.Notifications/Controllers/` | HTTP-маршруты Notifications                                         |
| `Auth/HabitTracker.Notifications/Consumers/`   | обработка событий об уведомлениях                                   |
| `Auth/HabitTracker.Notifications/Hubs/`        | SignalR Hub                                                         |
| `Auth/HabitTracker.Notifications/Services/`    | доставка уведомлений, перенос напоминаний и клиент календаря WebAPI |
| `Auth/HabitTracker.Notifications/Data/`        | хранение и история уведомлений в MongoDB                            |
| `Auth/HabitTracker.Contracts/`                 | контракты событий между сервисами                                   |
| `Auth/HabitTracker.Messaging/`                 | общая логика RabbitMQ и outbox                                      |
| `Auth/HabitTracker.Observability/`             | общие логи, метрики и трассировка                                   |
| `habit-frontend/src/`                          | компоненты интерфейса и клиентская логика                           |
| `deploy/`                                      | конфигурация инфраструктуры                                         |

## События RabbitMQ

Сервисы обмениваются событиями через MassTransit в virtual host `habit-tracker`. Топология описана в `deploy/rabbitmq/definitions.json`, имена exchange для контрактов — в `Auth/HabitTracker.Messaging/RabbitMqSettings.cs`, обработчики очередей — в `WorkerEndpoint.cs` и `NotificationsApplication.cs`. Exchange имеют тип `fanout`, очереди — `classic`; они durable и не удаляются автоматически.

| Контракт                     | Exchange                         | Отправитель → обработчик | Очередь                  |
| ---------------------------- | -------------------------------- | ------------------------ | ------------------------ |
| `HabitChangedV1`             | `habit-changed-v1`               | WebAPI → Worker          | `worker-habit-events-v1` |
| `SummarySettingsChangedV1`   | `summary-settings-changed-v1`    | WebAPI → Worker          | `worker-habit-events-v1` |
| `DailyListSettingsChangedV1` | `daily-list-settings-changed-v1` | WebAPI → Worker          | `worker-habit-events-v1` |
| `TimeZoneChangedV1`          | `time-zone-changed-v1`           | WebAPI → Worker          | `worker-habit-events-v1` |
| `ReminderSnoozedV1`          | `reminder-snoozed-v1`            | Notifications → Worker   | `worker-habit-events-v1` |
| `NotificationReadyV1`        | `notification-ready-v1`          | Worker → Notifications   | `notifications-ready-v1` |
| `NotificationReadyV2`        | `notification-ready-v2`          | Worker → Notifications   | `notifications-ready-v1` |

`NotificationReadyV1` используется для напоминаний о привычках и ежедневных сводок; `NotificationReadyV2` — для утреннего плана, вечернего списка невыполненных привычек и отложенных напоминаний. Обе версии обрабатывает `NotificationReadyConsumer` в одной очереди `notifications-ready-v1`.

Дополнительные функции управляются флагом `Features__HabitExtensionsEnabled` в WebAPI и Notifications; в Kubernetes-манифестах он включён.

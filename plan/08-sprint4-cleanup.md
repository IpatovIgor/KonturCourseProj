# Временные отключения и уборка после спринта 3

В спринте 3 дневная сводка выключена флагом во всех трёх бэкенд-сервисах. Настройки пользователей и история сохраняются. Обычные напоминания доставляются по расписанию с учётом отметок. Утренний список запланированных привычек и вечернее уведомление о невыполненных остаются отдельными сценариями спринта 4.

## Выполненная уборка

Выбран вариант сохранения дневной сводки. Удалены временный флаг из WebAPI, Worker и Notifications, параметры тестовых фикстур и настройки из `.env.example`, Compose и шаблона облачного ConfigMap. Сохранены общий флаг уведомлений, пользовательское включение сводки, форма с обработкой `404`, контракты v1, очереди и история.

Скрипт отката сохранён: прекращение поддержки образов до спринта 3 не подтверждено. Утренний список привычек и вечернее уведомление о невыполненных остаются отдельными задачами.

Для проверки сводки включить её в интерфейсе и выбрать ближайшее будущее время по часовому поясу аккаунта. Новые аккаунты по умолчанию не получают сводку. Изменения кода и конфигурации применяются через `docker compose up -d --build --wait`.

### Обновление облачного стенда

Обычный CD применяет манифесты приложений из `deploy/k8s` и использует существующий `backend-config`. Шаблон `deploy/k8s/infra` применяется отдельно администратором. Команды ниже выполнять в контексте целевого кластера с правом изменения ConfigMap.

1. До выкладки записать прежнее значение ключа для возможного отката.

   ```bash
   kubectl -n habit-tracker get configmap backend-config -o jsonpath='{.data.Features__DailySummaryEnabled}'
   ```

2. Выложить новые образы через CD. `apply-release.sh` обновляет Notifications, WebAPI, Worker и frontend по очереди и ждёт готовности каждого. До завершения релиза сохранить прежний ключ в ConfigMap. Старый Worker сохраняет прежний режим до обновления WebAPI, а автоматический откат получает прежнюю конфигурацию.
3. После успешного релиза удалить устаревший ключ из действующего ConfigMap.

   ```bash
   kubectl -n habit-tracker patch configmap backend-config --type=merge -p '{"data":{"Features__DailySummaryEnabled":null}}'
   ```

Новые версии сервисов игнорируют этот ключ. Его удаление после релиза не требует перезапуска Pod.

### Откат на версию с временным флагом

До возврата старых образов восстановить сохранённое значение в `backend-config`. Для прежнего стенда спринта 3 оно равно `false`.

```bash
kubectl -n habit-tracker patch configmap backend-config --type=merge -p '{"data":{"Features__DailySummaryEnabled":"false"}}'
```

Если до уборки сводка была включена на стенде, восстановить `true`. Затем выложить предыдущий набор digest через CD и дождаться готовности приложений. Новые Pod старых версий получат восстановленный флаг из ConfigMap. Для локального Compose вернуть прежние `.env` и `compose.yaml` вместе с версией приложения и пересоздать сервисы.

Проверки после уборки:

- `dotnet test Auth/WebApplication1.sln -m:1` с тестовыми MongoDB replica set и RabbitMQ: WebAPI 74, Notifications 21, Worker 41; всего 136 успешно, без пропусков.
- `npm test` в `habit-frontend`: 25 успешно; `npm run build` и `npm run lint` прошли.
- `docker compose config -q` и `git diff --check` прошли. Ссылки на временный флаг удалены из кода и шаблонов конфигурации. Действующий облачный ConfigMap очищается после релиза по инструкции выше.
- Регрессионные тесты подтверждают пользовательское включение/выключение сводки, SignalR и сохранение истории после перезапуска. По результатам ревью исправлен порядок выкладки и добавлены инструкции обновления конфигурации и отката.
- `node --test deploy/k8s/apply-release.test.mjs` проверяет порядок применения и ожидания готовности сервисов, а также остановку релиза при сбое WebAPI до обновления Worker. Проверка выполняется в CI. На Windows с Git Bash задать `BASH_PATH` до запуска теста.

Ручная приёмка на развёрнутом стенде и облачный деплой не выполнялись.

Ниже сохранён исходный план для истории; инструкции по временному флагу относятся к версии до уборки.

## Как вернуть дневную сводку (до уборки)

1. В корневом `.env` задать `HABIT_TRACKER_DAILY_SUMMARY_ENABLED=true` и выполнить `docker compose up -d --wait`. Если менялся код, использовать `docker compose up -d --build --wait`. Для облачного стенда передать `Features__DailySummaryEnabled=true` в WebAPI, Worker и Notifications вместе с остальной конфигурацией релиза.
2. В интерфейсе открыть «Дневная сводка», включить её для тестового аккаунта и выбрать ближайшее будущее время по часовому поясу аккаунта. Флаг открывает функцию на стенде. `GET /api/profile/summary-settings` возвращает отдельные настройки пользователя, у нового аккаунта сводка выключена.
3. Проверить, что сводка появляется один раз через SignalR и в истории. Проверить обычное напоминание и его пропуск при отметке до срока по [сценариям приёмки](07-ci-cd-and-acceptance.md#матрица-сценариев-для-спринтов).

## Где стоит временное отключение

| Место | Что проверяет флаг |
|---|---|
| [`.env.example`](../.env.example), [`compose.yaml`](../compose.yaml) | `HABIT_TRACKER_DAILY_SUMMARY_ENABLED` по умолчанию равен `false`. Compose передаёт его всем трём сервисам как `Features__DailySummaryEnabled`. |
| [`NotificationFeatures.cs`](../Auth/WebApplication1/Services/NotificationFeatures.cs), [`Program.cs`](../Auth/WebApplication1/Program.cs), [`NotificationSettingsEndpointAttribute.cs`](../Auth/WebApplication1/Controllers/NotificationSettingsEndpointAttribute.cs), [`ProfileController.cs`](../Auth/WebApplication1/Controllers/ProfileController.cs), [`WorkerSchedules.cs`](../Auth/WebApplication1/Services/WorkerSchedules.cs) | Прячет GET/PUT настроек сводки и запрещает её отправку во внутренней проверке Worker. |
| [`WorkerOptions.cs`](../Auth/HabitTracker.Worker/Configuration/WorkerOptions.cs), [`Program.cs`](../Auth/HabitTracker.Worker/Program.cs), [`SchedulerService.cs`](../Auth/HabitTracker.Worker/Services/SchedulerService.cs), [`JobExecutorService.cs`](../Auth/HabitTracker.Worker/Services/JobExecutorService.cs) | Останавливает планирование и пропускает уже созданные задания сводки. |
| [`NotificationReadyConsumer.cs`](../Auth/HabitTracker.Notifications/Consumers/NotificationReadyConsumer.cs) | Подтверждает события `dailySummary` из очереди, пропуская запись и отправку. |
| [`HabitTracker.jsx`](../habit-frontend/src/HabitTracker.jsx), [`SummarySettings.jsx`](../habit-frontend/src/notifications/SummarySettings.jsx), [`SettingsForm.jsx`](../habit-frontend/src/notifications/SettingsForm.jsx) | React скрывает блок, когда запрос настроек получает `404`. Своего флага у фронтенда нет. |

## Что убрать после приёмки спринта 4

**Если сводка остаётся в продукте и отдельный выключатель больше не нужен**, убрать обе переменные из шаблонов, локальной и облачной конфигурации, затем убрать проверки этого флага из перечисленного кода. Обновить описание в [README](../README.md) и [контракте API](../docs/api.md#настройки-уведомлений). Сохранить общий флаг `Features__NotificationsEnabled`, проверку `user.SummaryEnabled`, форму настроек и историю. Удалить тесты выключенного режима сводки из `WorkerScheduleHttpTests.cs`, `ExecutionTests.cs` и `NotificationsIntegrationTests.cs` и соответствующие параметры фикстур. В React сохранить обработку `404`, пока общий флаг может скрыть маршруты.

**Если новая функция заменяет старую дневную сводку**, сначала проверить ссылки и обращения к её API. Кандидаты на удаление после замены — `SummarySettings.jsx`, текущий `ProfileController.cs`, [`SummarySettingsChangedConsumer.cs`](../Auth/HabitTracker.Worker/Consumers/SummarySettingsChangedConsumer.cs) и [`SummarySchedule.cs`](../Auth/HabitTracker.Worker/Models/SummarySchedule.cs). В том же изменении убрать их вызовы, регистрации и тесты. Перед удалением `SummarySettingsChangedV1` проверить невычитанные сообщения и outbox, затем согласованно обновить RabbitMQ bindings, bootstrap, replay и тесты. Сохранить общую очередь `worker-habit-events-v1`, SignalR и обработку уже сохранённых уведомлений `dailySummary` в истории.

**Скрипт отката** [`rollback-reminder-date.js`](../scripts/rollback-reminder-date.js) можно удалить вместе со ссылками на него в планах [деплоя](05-deployment.md#откат-на-версию-до-спринта-3) и [CI/CD](07-ci-cd-and-acceptance.md#доставка-только-проверенного-коммита), когда команда перестанет поддерживать откат на образы до спринта 3.

После уборки выполнить поиск `DailySummaryEnabled|DAILY_SUMMARY_ENABLED|daily_summary_disabled`, проверить оставшиеся ссылки и прогнать backend и frontend тесты. На стенде проверить напоминание, пропуск выполненной привычки, доставку через SignalR и чтение старой истории.

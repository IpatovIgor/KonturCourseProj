import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'
import { HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr'
import { reminderWindow, assertReminderCount } from './smoke-checks.mjs'

const base = new URL(process.argv[2])
// В k3s планировщик и исполнитель опрашивают задания независимо, с интервалом в одну минуту.
const reminderGrace = 160_000
const runId = randomUUID()

async function request(path, expected, { method = 'GET', body, token } = {}) {
  let response
  try {
    response = await fetch(new URL(path, base), {
      method,
      headers: {
        ...(token && { Authorization: 'Bearer ' + token }),
        ...(body !== undefined && { 'Content-Type': 'application/json' }),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: AbortSignal.timeout(15_000),
    })
  } catch {
    throw new Error(method + ' ' + path + ' did not respond')
  }
  assert.equal(response.status, expected, method + ' ' + path)
  return expected === 204 ? undefined : response.json()
}

async function createAccount(role) {
  const email = 'ci-' + role + '-' + runId + '@example.test'
  const password = randomUUID() + 'aA1!'
  await request('/api/auth/register', 201, {
    method: 'POST', body: { nickName: 'CI ' + role, email, password },
  })
  const { token } = await request('/api/auth/login', 200, {
    method: 'POST', body: { email, password },
  })
  assert.ok(typeof token === 'string' && token.length > 0, 'Login did not return a token')
  return token
}

function connect(token, received) {
  const hub = new HubConnectionBuilder()
    .withUrl(new URL('/hubs/notifications', base).href, {
      accessTokenFactory: () => token,
      transport: HttpTransportType.WebSockets,
      timeout: 15_000,
    })
    .configureLogging(LogLevel.None)
    .build()
  hub.on('NotificationReceived', message => received.push(message))
  return hub
}

async function startHub(hub) {
  try {
    await hub.start()
  } catch {
    throw new Error('Could not open the SignalR WebSocket')
  }
}

async function until(deadline, check, description) {
  do {
    const value = await check()
    if (value) return value
    await delay(3000)
  } while (Date.now() < deadline)
  throw new Error(description + ' timed out')
}

async function nextReminder(localDay) {
  // Готовим отметку и сводку после наступления локальной даты напоминания, чтобы они относились к одному дню.
  let window = reminderWindow(Date.now(), localDay, reminderGrace)
  while (!window.ready) {
    await delay(30_000)
    window = reminderWindow(Date.now(), localDay, reminderGrace)
  }
  return window.due
}

const fixtures = []
const connections = []
let owner

async function createHabit(due, title, localClock) {
  const name = 'CI smoke ' + title + ' ' + runId
  const reminder = { enabled: true, localTime: localClock.format(due) }
  const created = await request('/api/habits', 201, {
    method: 'POST', token: owner, body: { name, daysOfWeek: [1, 2, 3, 4, 5, 6, 7], reminder },
  })
  assert.ok(typeof created.id === 'string' && created.id.length > 0, 'Habit ID missing')
  const path = '/api/habits/' + encodeURIComponent(created.id)
  fixtures.push(path)
  const habit = await request(path, 200, { token: owner })
  assert.equal(habit.name, name)
  assert.deepEqual(await request(path + '/reminder', 200, { token: owner }), reminder)
  return created.id
}

async function main() {
  owner = await createAccount('owner')
  const observer = await createAccount('observer')
  const { timeZoneId } = await request('/api/habits/today', 200, { token: owner })
  assert.ok(timeZoneId, 'The current calendar did not return a time zone')
  const daysOfWeek = [1, 2, 3, 4, 5, 6, 7]
  const routine = await request('/api/habits', 201, {
    method: 'POST', token: owner, body: { name: 'CI CRUD ' + runId, daysOfWeek },
  })
  const routinePath = '/api/habits/' + encodeURIComponent(routine.id)
  fixtures.push(routinePath)
  const date = routine.startDate
  const updated = await request(routinePath, 200, {
    method: 'PUT', token: owner, body: { name: 'CI edited ' + runId, daysOfWeek },
  })
  assert.equal(updated.name, 'CI edited ' + runId)
  const completion = routinePath + '/completions/' + date
  await request(completion, 204, { method: 'PUT', token: owner })
  await request(completion, 204, { method: 'PUT', token: owner })
  const range = '?from=' + date + '&to=' + date
  const history = await request(routinePath + '/history' + range, 200, { token: owner })
  assert.deepEqual(history.days, [{ date, status: 'completed' }])
  const statistics = await request(routinePath + '/statistics' + range, 200, { token: owner })
  assert.equal(statistics.plannedDays, 1)
  assert.equal(statistics.completedDays, 1)
  assert.equal(statistics.completionRatePercent, 100)
  await request(completion, 204, { method: 'DELETE', token: owner })
  await request(completion, 204, { method: 'DELETE', token: owner })
  const afterUndo = await request(routinePath + '/statistics' + range, 200, { token: owner })
  assert.equal(afterUndo.completedDays, 0)
  assert.equal(afterUndo.pendingDays + afterUndo.missedDays, 1)
  await request(routinePath, 204, { method: 'DELETE', token: owner })
  assert.ok((await request(routinePath, 200, { token: owner })).archivedAt)
  const active = await request('/api/habits?status=active', 200, { token: owner })
  assert.ok(active.items.every(item => item.id !== routine.id))
  const archived = await request('/api/habits?status=archived', 200, { token: owner })
  assert.ok(archived.items.some(item => item.id === routine.id))
  const localClock = new Intl.DateTimeFormat('en-GB', {
    timeZone: timeZoneId, hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
  })
  const localDay = new Intl.DateTimeFormat('en-CA', { timeZone: timeZoneId, dateStyle: 'short' })
  const received = []
  const observed = []
  const ownerHub = connect(owner, received)
  const observerHub = connect(observer, observed)
  connections.push(ownerHub, observerHub)
  await Promise.all(connections.map(startHub))

  const firstDue = await nextReminder(localDay)
  const reminderDate = (await request('/api/habits/today', 200, { token: owner })).date
  const onlineHabit = await createHabit(firstDue, 'online', localClock)
  const completedHabit = await createHabit(firstDue, 'completed before due', localClock)
  await request('/api/habits/' + encodeURIComponent(completedHabit) + '/completions/' + reminderDate, 204, {
    method: 'PUT', token: owner,
  })
  await request('/api/profile/summary-settings', 200, {
    method: 'PUT', token: owner, body: { enabled: true, localTime: localClock.format(firstDue) },
  })
  await request('/api/habits/' + encodeURIComponent(onlineHabit), 404, { token: observer })

  const online = await until(firstDue + reminderGrace, () =>
    received.find(item => item.kind === 'habitReminder' && item.habitId === onlineHabit && item.localDate === reminderDate),
  'Online reminder')
  const summary = await until(firstDue + reminderGrace, () => received.find(item => item.kind === 'dailySummary' && item.localDate === reminderDate),
    'Daily summary')
  assert.deepEqual([summary.planned, summary.completed, summary.pending], [2, 1, 1])
  // Не закрываем соединение до конца окна доставки, чтобы обнаружить запоздавшие дубликаты.
  await delay(Math.max(0, firstDue + reminderGrace - Date.now()))
  assertReminderCount(received, { habitId: onlineHabit, localDate: reminderDate }, 1)
  assertReminderCount(received, { habitId: completedHabit, localDate: reminderDate }, 0)
  await request('/api/profile/summary-settings', 200, {
    method: 'PUT', token: owner, body: { enabled: false, localTime: localClock.format(firstDue) },
  })
  await ownerHub.stop()
  const secondDue = await nextReminder(localDay)
  const offlineHabit = await createHabit(secondDue, 'offline', localClock)
  const notificationHistory = async token => (await request('/api/notifications', 200, { token })).items
  const offline = await until(secondDue + reminderGrace, async () =>
    (await notificationHistory(owner)).find(item => item.kind === 'habitReminder' && item.habitId === offlineHabit),
  'Offline reminder')

  await startHub(ownerHub)
  const saved = await notificationHistory(owner)
  assert.ok(saved.every(item => item.habitId !== completedHabit), 'A completed habit generated a reminder')
  assert.equal(saved.filter(item => item.habitId === onlineHabit && item.id === online.id).length, 1)
  assert.equal(saved.filter(item => item.habitId === offlineHabit && item.id === offline.id).length, 1)
  assert.equal(saved.filter(item => [onlineHabit, offlineHabit].includes(item.habitId)).length, 2)
  assert.equal(observed.length, 0, 'Another account received a SignalR notification')
  assert.equal((await notificationHistory(observer)).length, 0, 'Another account can see notification history')
  const readPath = '/api/notifications/' + encodeURIComponent(offline.id) + '/read'
  await request(readPath, 404, { method: 'PUT', token: observer })
  await request(readPath, 204, { method: 'PUT', token: owner })
  await request(readPath, 204, { method: 'PUT', token: owner })
  assert.ok((await notificationHistory(owner)).find(item => item.id === offline.id)?.readAtUtc, 'Read status was not saved')
  console.log('Online notification diagnostics: ' + JSON.stringify({ correlationId: online.correlationId, traceId: online.traceId }))
}

try {
  await main()
  console.log('Release smoke passed: JWT, CRUD, completions, history, statistics, archive, reminders, daily summary, WebSocket, offline history and account isolation.')
} catch (error) {
  console.error('Release smoke failed: ' + error.message)
  process.exitCode = 1
} finally {
  await Promise.allSettled(connections.map(hub => hub.stop()))
  if (owner) {
    try {
      await request('/api/profile/summary-settings', 200, {
        method: 'PUT', token: owner, body: { enabled: false, localTime: '21:00' },
      })
    } catch {
      console.error('Could not disable the synthetic account daily summary')
      process.exitCode = 1
    }
  }
  for (const path of fixtures) {
    try {
      await request(path, 204, { method: 'DELETE', token: owner })
    } catch {
      console.error('Could not archive the synthetic habit ' + path)
      process.exitCode = 1
    }
  }
}

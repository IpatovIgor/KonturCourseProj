import { useRef, useState } from 'react'
import { errorMessage } from '../api.js'
import { displayDate } from '../habitDisplay.js'

function text(item) {
  if (item.kind === 'habitReminder' || item.kind === 'habitReminderSnooze') return 'Пора выполнить привычку «' + item.habitName + '».'
  if (item.kind === 'morningPlan') return 'План привычек на сегодня'
  if (item.kind === 'eveningPending') return 'Осталось выполнить сегодня'
  return 'Выполнено ' + item.completed + ' из ' + item.planned + '. Осталось ' + item.pending + '.'
}

export default function NotificationPanel({ items, unreadCount, loading, error, retry, markRead, snooze, onOpenHabit, locked, currentDate }) {
  const [limit, setLimit] = useState(20)
  const [readError, setReadError] = useState('')
  const pending = useRef(new Set())
  const [reading, setReading] = useState([])
  const [snoozing, setSnoozing] = useState([])
  const [accepted, setAccepted] = useState([])

  async function postpone(id) {
    if (pending.current.has(id)) return
    pending.current.add(id)
    setSnoozing([...pending.current])
    try { await snooze(id); setAccepted((previous) => [...previous, id]) }
    catch (error) { setReadError(errorMessage(error)) }
    finally { pending.current.delete(id); setSnoozing([...pending.current]) }
  }

  async function read(id) {
    if (pending.current.has(id)) return
    pending.current.add(id)
    setReading([...pending.current])
    setReadError('')
    try {
      await markRead(id)
    } catch (requestError) {
      setReadError(errorMessage(requestError))
    } finally {
      pending.current.delete(id)
      setReading([...pending.current])
    }
  }

  return (
    <details className="panel notification-panel">
      <summary>Уведомления <span className="muted">Непрочитанных · {unreadCount}</span></summary>
      {loading && <p className="muted" role="status">Загрузка уведомлений…</p>}
      {error && <div className="feedback">
        <p className="error" role="alert">{errorMessage(error)}</p>
        <button type="button" onClick={retry}>Обновить уведомления</button>
      </div>}
      {readError && <p className="error" role="alert">{readError}</p>}
      {!loading && !error && items.length === 0 && <p className="muted">Уведомлений пока нет.</p>}
      {items.length > 0 && <ul className="habit-list">
        {items.slice(0, limit).map((item) => (
          <li className={'habit-row' + (item.readAtUtc ? '' : ' notification-unread')} key={item.id}>
            <div>
              <p>{text(item)}</p>
              {item.items?.length > 0 && <ul>{item.items.map((habit) => <li key={habit.habitId}><button className="text-button" disabled={locked} onClick={() => onOpenHabit?.(habit.habitId)}>{habit.habitName}</button></li>)}</ul>}
              <time className="muted" dateTime={item.localDate}>{displayDate(item.localDate)}</time>
            </div>
            <div className="actions">
              {snooze && item.kind === 'habitReminder' && item.localDate === currentDate && <>{item.snoozeDueAtUtc || accepted.includes(item.id) ? <span role="status">Запрос принят</span> : <button type="button" disabled={snoozing.includes(item.id)} onClick={() => postpone(item.id)}>Напомнить через 30 минут</button>}</>}
              {item.habitId && onOpenHabit && <button type="button" disabled={locked} onClick={() => onOpenHabit(item.habitId)}>Открыть привычку</button>}
              {!item.readAtUtc && <button type="button" disabled={reading.includes(item.id)} onClick={() => read(item.id)}>Прочитано</button>}
            </div>
          </li>
        ))}
      </ul>}
      {items.length > limit && <button type="button" onClick={() => setLimit(limit + 20)}>Загрузить ещё</button>}
    </details>
  )
}

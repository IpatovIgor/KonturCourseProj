import { useCallback, useState } from 'react'
import { errorMessage } from './api.js'
import useQuery from './useQuery.js'
import QueryState from './QueryState.jsx'
import { displayDate } from './habitDisplay.js'

export function ProfileSettings({ api, onChanged }) {
  const query = useQuery(api.profile)
  const [zone, setZone] = useState(null)
  const [pending, setPending] = useState(false)
  const [feedback, setFeedback] = useState('')
  async function save(event) {
    event.preventDefault()
    if (pending) return
    setPending(true)
    try {
      const saved = await api.saveTimeZone(zone ?? query.data.timeZoneId)
      setZone(saved.timeZoneId)
      setFeedback('Часовой пояс сохранён. Расписание обновлено.')
      onChanged()
    } catch (error) { setFeedback(errorMessage(error)) }
    finally { setPending(false) }
  }
  return <details className="panel"><summary>Профиль и часовой пояс</summary>
    <QueryState query={query} />
    {query.data && <form className="form-stack" onSubmit={save}>
      <p>{query.data.nickName} · {query.data.email}</p>
      <label>Часовой пояс IANA<input required list="time-zones" value={zone ?? query.data.timeZoneId} onChange={(event) => setZone(event.target.value)} disabled={pending} /></label>
      <datalist id="time-zones">{['Asia/Yekaterinburg', 'Europe/Moscow', 'Europe/Kaliningrad', 'Asia/Novosibirsk', 'Asia/Vladivostok', 'UTC'].map((value) => <option key={value} value={value} />)}</datalist>
      <p className="muted">Новый пояс действует сразу. Даты сохранённых отметок сохраняются.</p>
      <button disabled={pending}>Сохранить часовой пояс</button>
    </form>}
    {feedback && <p role="status">{feedback}</p>}
  </details>
}

function Counts({ item }) {
  return <span>Выполнено {item.completedDays} из {item.plannedDays} · Пропущено {item.missedDays} · Ожидают {item.pendingDays} · {item.completionRatePercent == null ? '—' : item.completionRatePercent + '%'}</span>
}

export function OverallStatistics({ api, today, revision, onOpenHabit }) {
  const [length, setLength] = useState(7)
  const load = useCallback((signal) => {
    const to = today.data?.date
    if (!to) return Promise.resolve(null)
    const start = new Date(to + 'T00:00:00Z')
    start.setUTCDate(start.getUTCDate() - length + 1)
    return api.aggregateStatistics({ from: start.toISOString().slice(0, 10), to }, signal)
  }, [api, length, today.data?.date])
  const query = useQuery(load, revision)
  return <section className="panel"><h2>Общая статистика</h2>
    <div className="actions">{[7, 30].map((days) => <button key={days} aria-pressed={length === days} onClick={() => setLength(days)}>{days} дней</button>)}</div>
    <QueryState query={query} />
    {query.data && <>
      <p><Counts item={query.data} /></p>
      <h3>По дням</h3><ul className="habit-list">{query.data.days.map((day) => <li className="habit-row" key={day.date}><time>{displayDate(day.date)}</time><Counts item={day} /></li>)}</ul>
      <h3>По привычкам</h3><ul className="habit-list">{query.data.habits.map((habit) => <li className="habit-row" key={habit.habitId}><button className="text-button" onClick={() => onOpenHabit(habit.habitId)}>{habit.name}</button><Counts item={habit} /></li>)}</ul>
    </>}
  </section>
}

export function PauseSettings({ api, id, today, revision, onChanged }) {
  const load = useCallback((signal) => api.pause(id, signal), [api, id])
  const query = useQuery(load, revision)
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  async function change(action) {
    if (pending) return
    setPending(true)
    setError('')
    try { await action(); onChanged() }
    catch (failure) { setError(errorMessage(failure)) }
    finally { setPending(false) }
  }
  const current = query.data?.current
  const earliestStart = current && current.from < today ? current.from : today
  return <section className="panel"><h2>Пауза привычки</h2><QueryState query={query} />
    {current && <p>Пауза с {displayDate(current.from)} по {displayDate(current.to)}</p>}
    <form className="form-stack" onSubmit={(event) => { event.preventDefault(); void change(() => api.savePause(id, { from: from || current?.from || today, to: to || current?.to || today })) }}>
      <label>С даты<input required type="date" min={earliestStart} value={from || current?.from || today || ''} onChange={(event) => setFrom(event.target.value)} disabled={pending} /></label>
      <label>По дату<input required type="date" min={from || current?.from || today} value={to || current?.to || today || ''} onChange={(event) => setTo(event.target.value)} disabled={pending} /></label>
      <div className="actions"><button disabled={pending || !today}>Сохранить паузу</button>{current && <button type="button" disabled={pending} onClick={() => change(() => api.endPause(id))}>{current.from > today ? 'Отменить паузу' : 'Завершить паузу сегодня'}</button>}</div>
    </form>
    {error && <p className="error" role="alert">{error}</p>}
  </section>
}

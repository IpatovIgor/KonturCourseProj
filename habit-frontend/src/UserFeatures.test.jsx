// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { OverallStatistics, PauseSettings, ProfileSettings } from './UserFeatures.jsx'
import NotificationPanel from './notifications/NotificationPanel.jsx'

afterEach(cleanup)

it('moves a future pause to an earlier future date', async () => {
  const api = {
    pause: vi.fn().mockResolvedValue({ current: { from: '2026-12-10', to: '2026-12-15' } }),
    savePause: vi.fn().mockResolvedValue({}),
  }
  const changed = vi.fn()
  render(<PauseSettings api={api} id="habit" today="2026-12-01" revision={0} onChanged={changed} />)
  await screen.findByRole('button', { name: 'Отменить паузу' })
  fireEvent.change(screen.getByLabelText('С даты'), { target: { value: '2026-12-05' } })
  expect(screen.getByLabelText('С даты').closest('form').checkValidity()).toBe(true)
  fireEvent.click(screen.getByRole('button', { name: 'Сохранить паузу' }))
  await waitFor(() => expect(changed).toHaveBeenCalledOnce())
  expect(api.savePause).toHaveBeenCalledWith('habit', { from: '2026-12-05', to: '2026-12-15' })
})

it('saves a timezone and refreshes the current calendar', async () => {
  const api = {
    profile: vi.fn().mockResolvedValue({ nickName: 'Ира', email: 'ira@example.com', timeZoneId: 'Asia/Yekaterinburg' }),
    saveTimeZone: vi.fn().mockResolvedValue({ timeZoneId: 'Europe/Moscow' }),
  }
  const changed = vi.fn()
  render(<ProfileSettings api={api} onChanged={changed} />)
  const input = await screen.findByLabelText('Часовой пояс IANA')
  fireEvent.change(input, { target: { value: 'Europe/Moscow' } })
  fireEvent.submit(input.closest('form'))
  await waitFor(() => expect(changed).toHaveBeenCalledOnce())
  expect(api.saveTimeZone).toHaveBeenCalledWith('Europe/Moscow')
})

it('requests calendar date ranges without browser timezone shifting', async () => {
  const counts = { plannedDays: 2, completedDays: 1, missedDays: 1, pendingDays: 0, completionRatePercent: 50 }
  const api = { aggregateStatistics: vi.fn().mockResolvedValue({ ...counts, days: [], habits: [] }) }
  render(<OverallStatistics api={api} today={{ data: { date: '2026-12-01' } }} revision={0} />)
  await screen.findByText(/Выполнено 1 из 2/)
  expect(api.aggregateStatistics.mock.calls[0][0]).toEqual({ from: '2026-11-25', to: '2026-12-01' })
  fireEvent.click(screen.getByRole('button', { name: '30 дней' }))
  await waitFor(() => expect(api.aggregateStatistics.mock.calls.at(-1)[0]).toEqual({ from: '2026-11-02', to: '2026-12-01' }))
})

it('ends an active pause and refreshes the habit', async () => {
  const api = { pause: vi.fn().mockResolvedValue({ current: { from: '2026-12-01', to: '2026-12-10' } }), endPause: vi.fn().mockResolvedValue({}) }
  const changed = vi.fn()
  render(<PauseSettings api={api} id="habit" today="2026-12-02" revision={0} onChanged={changed} />)
  fireEvent.click(await screen.findByRole('button', { name: 'Завершить паузу сегодня' }))
  await waitFor(() => expect(changed).toHaveBeenCalledOnce())
  expect(api.endPause).toHaveBeenCalledWith('habit')
})

it('opens habits from lists and only offers snooze on original reminders', async () => {
  const open = vi.fn()
  const snooze = vi.fn().mockResolvedValue({ dueAtUtc: '2026-12-01T10:30:00Z' })
  const items = [
    { id: 'list', kind: 'eveningPending', localDate: '2026-12-01', items: [{ habitId: 'h1', habitName: 'Чтение' }], readAtUtc: 'read' },
    { id: 'original', kind: 'habitReminder', habitName: 'Чтение', localDate: '2026-12-01', readAtUtc: 'read' },
    { id: 'repeat', kind: 'habitReminderSnooze', habitName: 'Чтение', localDate: '2026-12-01', readAtUtc: 'read' },
  ]
  render(<NotificationPanel currentDate="2026-12-01" items={items} unreadCount={0} onOpenHabit={open} snooze={snooze} />)
  fireEvent.click(screen.getByRole('button', { name: 'Чтение' }))
  expect(open).toHaveBeenCalledWith('h1')
  expect(screen.getAllByRole('button', { name: 'Напомнить через 30 минут' })).toHaveLength(1)
  fireEvent.click(screen.getByRole('button', { name: 'Напомнить через 30 минут' }))
  await screen.findByText('Запрос принят')
  expect(snooze).toHaveBeenCalledOnce()
})

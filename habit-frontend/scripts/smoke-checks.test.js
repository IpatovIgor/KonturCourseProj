import { describe, expect, it } from 'vitest'
import { reminderWindow, assertReminderCount } from './smoke-checks.mjs'

const localDay = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Yekaterinburg', dateStyle: 'short' })
const grace = 160_000

describe('reminder smoke checks', () => {
  it('waits for the reminder day before preparing completion and summary', () => {
    const now = Date.parse('2026-12-02T18:56:30Z')
    expect(reminderWindow(now, localDay, grace).ready).toBe(false)
    const afterMidnight = Date.parse('2026-12-02T19:00:00Z')
    const window = reminderWindow(afterMidnight, localDay, grace)
    expect(window.ready).toBe(true)
    expect(localDay.format(window.due)).toBe(localDay.format(afterMidnight))
    expect(localDay.format(window.due + grace)).toBe(localDay.format(afterMidnight))
  })

  it('keeps a safe deadline on the current day', () => {
    const now = Date.parse('2026-12-02T18:54:30Z')
    expect(reminderWindow(now, localDay, grace)).toEqual({ ready: true, due: Date.parse('2026-12-02T18:56:00Z') })
  })

  const reminder = { id: 'notice', kind: 'habitReminder', habitId: 'habit', localDate: '2026-12-03' }
  it('accepts one matching live delivery', () => {
    expect(() => assertReminderCount([reminder], reminder, 1)).not.toThrow()
  })
  it.each([reminder, { ...reminder, id: 'another-notice' }])('rejects duplicate delivery', duplicate => {
    expect(() => assertReminderCount([reminder, duplicate], reminder, 1)).toThrow()
  })
  it('rejects missing delivery and delivery for the wrong day', () => {
    expect(() => assertReminderCount([], reminder, 1)).toThrow()
    expect(() => assertReminderCount([{ ...reminder, localDate: '2026-12-02' }], reminder, 1)).toThrow()
  })
  it('checks suppression for the completed habit', () => {
    expect(() => assertReminderCount([], reminder, 0)).not.toThrow()
    expect(() => assertReminderCount([reminder], reminder, 0)).toThrow()
  })
})

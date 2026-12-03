import assert from 'node:assert/strict'

export function reminderWindow(now, localDay, grace) {
  const minute = 60_000
  let due = Math.floor(now / minute) * minute + 2 * minute
  while (localDay.format(due) !== localDay.format(due + grace)) {
    due += minute
  }
  return { due, ready: localDay.format(now) === localDay.format(due) }
}

export function assertReminderCount(received, { habitId, localDate }, expected) {
  const matching = received.filter(item => item.kind === 'habitReminder'
    && item.habitId === habitId && item.localDate === localDate)
  assert.equal(matching.length, expected, 'Unexpected number of live reminders for habit ' + habitId + ' on ' + localDate)
}

export function createNotificationsApi(http) {
  const data = (request) => request.then((response) => response.data)
  const reminder = (id) => '/habits/' + encodeURIComponent(id) + '/reminder'
  const summary = '/profile/summary-settings'

  return {
    history: (cursor, signal) => data(http.get('/notifications', { params: { limit: 20, cursor }, signal })),
    markRead: (id, signal) => http.put('/notifications/' + encodeURIComponent(id) + '/read', null, { signal }),
    getReminder: (id, signal) => data(http.get(reminder(id), { signal })),
    saveReminder: (id, settings, signal) => data(http.put(reminder(id), settings, { signal })),
    getSummary: (signal) => data(http.get(summary, { signal })),
    saveSummary: (settings, signal) => data(http.put(summary, settings, { signal })),
    getMorning: (signal) => data(http.get('/profile/daily-list-settings/morning-plan', { signal })),
    saveMorning: (settings, signal) => data(http.put('/profile/daily-list-settings/morning-plan', settings, { signal })),
    getEvening: (signal) => data(http.get('/profile/daily-list-settings/evening-pending', { signal })),
    saveEvening: (settings, signal) => data(http.put('/profile/daily-list-settings/evening-pending', settings, { signal })),
    snooze: (id, signal) => data(http.post('/notifications/' + encodeURIComponent(id) + '/snooze', null, { signal })),
  }
}

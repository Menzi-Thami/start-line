import type { ReminderDevice } from '../../lib/types'

// Only an opaque account identity and registration metadata: never push addresses, keys or access tokens.
// No email fallback: an unavailable stable identity must not cause one account to inherit another's opt-in.
const key = (accountId: string) => `taperday:notification-device:${encodeURIComponent(accountId)}`
const time = (value: unknown) => typeof value === 'string' && /^([01]\d|2[0-3]):[0-5]\d:[0-5]\d$/.test(value)

export function rememberedDevice(accountId: string | undefined): ReminderDevice | null {
  if (!accountId) return null
  try {
    const value: unknown = JSON.parse(localStorage.getItem(key(accountId)) ?? 'null')
    if (!value || typeof value !== 'object' || !('id' in value) || typeof value.id !== 'string'
      || !('deviceKey' in value) || typeof value.deviceKey !== 'string' || !/^[a-f0-9]{64}$/.test(value.deviceKey)
      || !('remindAt' in value) || typeof value.remindAt !== 'string'
      || !time(value.remindAt) || !('weekAhead' in value) || typeof value.weekAhead !== 'boolean') return null
    for (const field of ['daily', 'morningReminders']) {
      if (field in value && typeof (value as Record<string, unknown>)[field] !== 'boolean') return null
    }
    if ('preferences' in value && value.preferences != null) {
      const prefs = value.preferences
      if (typeof prefs !== 'object') return null
      const fields = prefs as Record<string, unknown>
      if (['runCongratulations', 'trainingReviews', 'longRunPreparation', 'racePreparation', 'connectionAlerts']
        .some(field => typeof fields[field] !== 'boolean') || !time(fields.preparationAt)
        || [fields.quietStart, fields.quietEnd].some(at => at != null && !time(at))) return null
    }
    return value as ReminderDevice
  } catch {
    return null
  }
}

export function rememberDevice(accountId: string | undefined, device: ReminderDevice | null): void {
  if (!accountId) return
  try {
    if (device) {
      const { id, deviceKey, remindAt, weekAhead, createdAt, daily, morningReminders, preferences } = device
      localStorage.setItem(key(accountId), JSON.stringify({ id, deviceKey, remindAt, weekAhead, createdAt, daily, morningReminders, preferences }))
    }
    else localStorage.removeItem(key(accountId))
  } catch {
    // Recovery still works during this visit if storage is unavailable.
  }
}

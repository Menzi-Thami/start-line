import { useEffect, useId, useRef, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import { addressOf, currentSubscription, deviceKeyOf, notificationsBlocked, pushSupport, subscribe, subscriptionNeedsRepair, unsubscribe } from '../../lib/push'
import type { NotificationPreferences, ReminderDevice } from '../../lib/types'
import { rememberDevice, rememberedDevice } from './device-binding'
import { RunnerLoading } from '../shared/RunnerLoading'

const DEFAULT_TIME = '06:00'
const NEW_PREFERENCES: NotificationPreferences = {
  runCongratulations: true, trainingReviews: true, longRunPreparation: true,
  racePreparation: true, connectionAlerts: true, preparationAt: '18:00:00', quietStart: '22:00:00', quietEnd: '06:00:00',
}
const EXISTING_PREFERENCES: NotificationPreferences = {
  ...NEW_PREFERENCES, trainingReviews: false, longRunPreparation: false, racePreparation: false, connectionAlerts: false,
  quietStart: null, quietEnd: null,
}

// Home offers reminders once: "Not now" is remembered on this device, and Account keeps the setting.
const OFFER_DISMISSED_KEY = 'taperday:reminder-offer-dismissed'
const REPAIR_SNOOZED_KEY = 'taperday:reminder-repair-snoozed'
const REPAIR_SNOOZE_MS = 7 * 24 * 60 * 60_000

/** "Not now" on the Home repair lasts a week. Account always offers it. */
function repairSnoozed(): boolean {
  try {
    const at = Date.parse(window.localStorage.getItem(REPAIR_SNOOZED_KEY) ?? '')
    return Number.isFinite(at) && Date.now() - at < REPAIR_SNOOZE_MS
  } catch {
    return false
  }
}
const offerDismissed = () => {
  try {
    return window.localStorage.getItem(OFFER_DISMISSED_KEY) !== null
  } catch {
    return false
  }
}

type State =
  | { kind: 'loading' }
  | { kind: 'hidden' }
  | { kind: 'ready'; publicKey: string; device: ReminderDevice | null; registered: boolean; connected: boolean }
  | { kind: 'error'; message: string }

/**
 * Account: reminders on this device, off until the runner turns them on. A notification at the time they pick on days
 * their plan has a run, built from the plan alone; on Mondays, if they like, that a new week and the coach's note are
 * waiting. Turning them off ends the browser's subscription and forgets the device.
 */
export function RemindersSection({ offer = false }: { offer?: boolean }) {
  const auth = useAuth()
  return <DeviceRemindersSection key={auth.account?.id ?? auth.account?.email ?? 'signed-out'} offer={offer} />
}

function DeviceRemindersSection({ offer }: { offer: boolean }) {
  const auth = useAuth()
  const authRef = useRef<typeof auth | null>(auth)
  const pending = useRef(false)
  const epoch = useRef(0)
  useEffect(() => {
    authRef.current = auth
    return () => { authRef.current = null; pending.current = false }
  }, [auth])
  const isCurrent = () => authRef.current === auth
  const support = pushSupport()
  const ids = { heading: useId(), toggle: useId(), time: useId(), week: useId(), daily: useId() }
  const [state, setState] = useState<State>({ kind: 'loading' })
  const [time, setTime] = useState(DEFAULT_TIME)
  const [weekAhead, setWeekAhead] = useState(true)
  const [daily, setDaily] = useState(true)
  const [morning, setMorning] = useState(true)
  const [preferences, setPreferences] = useState<NotificationPreferences>(NEW_PREFERENCES)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ tone: 'done' | 'error'; text: string } | null>(null)
  const [dismissed, setDismissed] = useState(offerDismissed)
  const [snoozed, setSnoozed] = useState(repairSnoozed)
  const dismiss = () => {
    try {
      window.localStorage.setItem(OFFER_DISMISSED_KEY, new Date().toISOString())
    } catch {
      // Storage blocked: the offer simply comes back on a later visit.
    }
    setDismissed(true)
  }
  const validPreferences = preferences.quietStart == null || preferences.quietStart !== preferences.quietEnd

  useEffect(() => {
    let cancelled = false
    const load = async () => {
      const pass = ++epoch.current
      try {
        const token = await auth.getToken()
        if (!token) throw new Error('Sign in again to see your reminders.')
        const reminders = await api.me.reminders.get(token)
        if (cancelled || pass !== epoch.current || pending.current) return
        if (!reminders.available || !reminders.publicKey) {
          setState({ kind: 'hidden' })
          return
        }
        // Failure to inspect the worker is an error, never evidence of an opted-out device.
        const subscription = support === 'supported' ? await currentSubscription() : null
        const key = subscription ? await deviceKeyOf(subscription.endpoint) : null
        const matched = reminders.devices.find(d => d.deviceKey === key)
        const remembered = rememberedDevice(auth.account?.id)
        const registered = matched ?? reminders.devices.find(d => d.id === remembered?.id)
        const device = registered ?? remembered
        const connected = !!(registered && subscription && registered.deviceKey === key
          && !subscriptionNeedsRepair(subscription, reminders.publicKey))
        if (cancelled || pass !== epoch.current || pending.current) return
        setState({ kind: 'ready', publicKey: reminders.publicKey, device, registered: !!registered, connected })
        setBusy(false)
        if (device) {
          if (registered) rememberDevice(auth.account?.id, registered)
          setTime(device.remindAt.slice(0, 5))
          setWeekAhead(device.weekAhead)
          setDaily(device.daily ?? false)
          setMorning(device.morningReminders ?? true)
          setPreferences(device.preferences ?? EXISTING_PREFERENCES)
        }
      } catch (error) {
        if (!cancelled && pass === epoch.current && !pending.current) setState({ kind: 'error', message: error instanceof Error ? error.message : 'Reminders didn’t load.' })
      }
    }
    const refresh = () => { if (document.visibilityState !== 'hidden' && !pending.current) void load() }
    const changed = (event: MessageEvent) => { if (event.data?.type === 'push-subscription-changed') refresh() }
    void load()
    window.addEventListener('focus', refresh)
    document.addEventListener('visibilitychange', refresh)
    navigator.serviceWorker?.addEventListener?.('controllerchange', refresh)
    navigator.serviceWorker?.addEventListener?.('message', changed)
    return () => {
      cancelled = true
      window.removeEventListener('focus', refresh)
      document.removeEventListener('visibilitychange', refresh)
      navigator.serviceWorker?.removeEventListener?.('controllerchange', refresh)
      navigator.serviceWorker?.removeEventListener?.('message', changed)
    }
  }, [auth, support])

  const keep = (publicKey: string, device: ReminderDevice) => {
    rememberDevice(auth.account?.id, device)
    setState({ kind: 'ready', publicKey, device, registered: true, connected: true })
  }

  if (state.kind === 'hidden') return offer ? null : (
    <p className="callout">Notifications are not available yet. Taperday needs to finish setting up notification delivery. Your phone’s permission alone does not turn on reminders.</p>
  )

  const withToken = async (action: (token: string) => Promise<void>) => {
    if (pending.current) return
    pending.current = true
    ++epoch.current
    setBusy(true)
    setMessage(null)
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Your sign-in has expired. Sign in again to carry on.')
      if (!isCurrent()) return
      await action(token)
    } catch (error) {
      if (!isCurrent()) return
      setMessage({ tone: 'error', text: error instanceof Error ? error.message : 'That didn’t work. Try again.' })
      if (error instanceof ApiError && error.code === 'reminders_expired' && state.kind === 'ready') setState({ ...state, connected: false, registered: false })
      if (state.kind === 'ready' && state.device) {
        setTime(state.device.remindAt.slice(0, 5))
        setWeekAhead(state.device.weekAhead)
        setDaily(state.device.daily ?? false)
        setMorning(state.device.morningReminders ?? true)
        setPreferences(state.device.preferences ?? EXISTING_PREFERENCES)
      }
    } finally {
      if (isCurrent()) { pending.current = false; setBusy(false) }
    }
  }

  const save = (publicKey: string, at: string, week: boolean, everyDay: boolean, prefs = preferences, morningEnabled = morning) =>
    withToken(async (token) => {
      const subscription = await currentSubscription()
      if (!isCurrent()) return
      if (!subscription || state.kind !== 'ready' || !state.connected || !state.device
        || await deviceKeyOf(subscription.endpoint) !== state.device.deviceKey || subscriptionNeedsRepair(subscription, publicKey)) {
        if (state.kind === 'ready') setState({ ...state, connected: false })
        throw new Error('This device’s reminders have expired. Tap Repair notification connection to reconnect it.')
      }
      const address = addressOf(subscription)
      const device = await api.me.reminders.turnOn(token, { ...address, remindAt: `${at}:00`, weekAhead: week, daily: everyDay, preferences: prefs, morningReminders: morningEnabled })
      if (!isCurrent()) return
      keep(publicKey, device)
      setPreferences(device.preferences ?? prefs)
    })

  const turnOn = async (publicKey: string, repair = false) => {
    if (pending.current) return
    pending.current = true
    ++epoch.current
    setBusy(true)
    setMessage(null)
    try {
      // Request permission directly from the tap, before token/network work can lose iOS user activation.
      const address = await subscribe(publicKey, state.kind === 'ready' ? state.device?.deviceKey : undefined, repair)
      if (!isCurrent()) return
      const token = await auth.getToken()
      if (!token) throw new Error('Your sign-in has expired. Sign in again to carry on.')
      if (!isCurrent()) return
      const device = await api.me.reminders.turnOn(token, { ...address, remindAt: `${time}:00`, weekAhead, daily,
        preferences: repair && state.kind === 'ready' && state.registered ? undefined : preferences,
        morningReminders: morning, ...(repair && state.kind === 'ready' && state.registered ? { repairDeviceId: state.device?.id } : {}) })
      if (!isCurrent()) return
      keep(publicKey, device)
      setTime(device.remindAt.slice(0, 5))
      setWeekAhead(device.weekAhead)
      setDaily(device.daily ?? false)
      setMorning(device.morningReminders ?? true)
      setPreferences(device.preferences ?? preferences)
      setMessage({
        tone: 'done',
        text: repair ? 'Notification connection repaired. Send a test notification to check this device.'
          : `Reminders are on.${morning ? ` Morning reminders are set for around ${time} in your time zone${daily ? ', including recovery days' : ' on workout days'}.` : ''}`,
      })
    } catch (error) {
      if (!isCurrent()) return
      if (error instanceof ApiError && error.code === 'reminders_expired' && state.kind === 'ready')
        setState({ ...state, connected: false, registered: false })
      setMessage({ tone: 'error', text: error instanceof Error ? error.message : 'That didn’t work. Try again.' })
    } finally {
      if (isCurrent()) { pending.current = false; setBusy(false) }
    }
  }

  const turnOff = (publicKey: string, device: ReminderDevice) =>
    withToken(async (token) => {
      await api.me.reminders.turnOff(token, device.id)
      if (!isCurrent()) return
      rememberDevice(auth.account?.id, null)
      await unsubscribe(device.deviceKey)
      if (!isCurrent()) return
      setState({ kind: 'ready', publicKey, device: null, registered: false, connected: false })
      setMessage({ tone: 'done', text: 'Reminders are off, and Taperday has forgotten this device.' })
    })

  const sendTest = () => withToken(async token => {
    if (state.kind !== 'ready' || !state.device || !state.connected) return
    const subscription = await currentSubscription()
    if (!isCurrent()) return
    if (!subscription || await deviceKeyOf(subscription.endpoint) !== state.device.deviceKey
      || subscriptionNeedsRepair(subscription, state.publicKey)) {
      setState({ ...state, connected: false })
      throw new Error('This device needs attention. Tap Repair notification connection, then send a test.')
    }
    const result = await api.me.reminders.test(token, state.device.id, state.device.deviceKey)
    if (!isCurrent()) return
    if (result.status === 'Accepted') {
      setMessage({ tone: 'done', text: 'The push service accepted your test. Check this device for a Taperday notification. Acceptance does not confirm it appeared; check Focus and notification settings if it is missing.' })
    } else if (result.status === 'PushUnavailable') {
      throw new Error('The push service is unavailable. Wait a minute, then try another test. Your settings have been kept.')
    } else {
      setState({ ...state, connected: false, registered: result.status !== 'SubscriptionExpired' })
      throw new Error('This notification connection needs repair. Tap Repair notification connection, then try another test.')
    }
  })

  const changePreferences = (patch: Partial<NotificationPreferences>) => {
    const next = { ...preferences, ...patch }
    setPreferences(next)
    if (next.quietStart && next.quietStart === next.quietEnd) {
      setMessage({ tone: 'error', text: 'Quiet hours need different start and end times. This change has not been saved.' })
      return
    }
    if (state.kind === 'ready' && state.device) void save(state.publicKey, time, weekAhead, daily, next)
  }

  if (offer) {
    // A previously enabled phone can lose its subscription while the app is closed.
    // Keep repairs explicit and separate from the one-time invitation.
    if (state.kind === 'ready' && state.device && !state.connected && support === 'supported') {
      if (snoozed) return null
      return <section className="section callout" aria-label="Notification connection">
        {notificationsBlocked()
          ? <p>Notifications are blocked on this device. Allow Taperday notifications in device settings.</p>
          : <>
            <p>This device’s notification connection needs attention.</p>
            <button type="button" className="link-button" disabled={busy}
              onClick={() => void turnOn(state.publicKey, true)}>Repair notification connection</button>
          </>}
        <button type="button" className="link-button" disabled={busy} onClick={() => {
          setSnoozed(true)
          try { window.localStorage.setItem(REPAIR_SNOOZED_KEY, new Date().toISOString()) } catch { /* hidden for this visit */ }
        }}>Not now</button>
        {message && <p role="alert">{message.text}</p>}
      </section>
    }
    if (dismissed || state.kind !== 'ready' || state.device || support === 'unsupported' || notificationsBlocked()) return null
    return (
      <section className="section callout" aria-label="Enable notifications">
        <h3>Want a reminder for your day?</h3>
        {support === 'home-screen-first' ? (
          <p>On iPhone or iPad, add Taperday to your home screen from Safari’s Share menu, then open it from there to turn reminders on.</p>
        ) : (
          <>
            <p>A short note about the day’s training, around 06:00. Change it any time in Account.</p>
            <button type="button" className="button" disabled={busy || !validPreferences} onClick={() => void turnOn(state.publicKey)}>Enable notifications</button>
          </>
        )}
        <button type="button" className="button button-quiet" disabled={busy} onClick={dismiss}>Not now</button>
        {message && <p role="alert" className="field-error">{message.text}</p>}
      </section>
    )
  }

  return (
    <section className="section" aria-labelledby={ids.heading}>
      <h3 id={ids.heading}>Notifications on this device</h3>
      <p>Reminders on this device, at times in your profile’s time zone.</p>

      {state.kind === 'loading' && <RunnerLoading label="Checking reminders…" compact />}
      {state.kind === 'error' && (
        <p className="field-error" role="alert">
          {state.message}
        </p>
      )}

      {state.kind === 'ready' && support === 'home-screen-first' && (
        <p className="callout">
          On an iPhone or iPad, reminders work once Taperday is on your home screen (iOS 16.4 or later). Add it from Safari’s Share menu,
          open it from there, then turn reminders on here. On Android and on a computer, they work in the browser.
        </p>
      )}
      {state.kind === 'ready' && support === 'unsupported' && (
        <p className="callout">This browser can’t show notifications from websites. Chrome, Edge, Firefox and Safari can.</p>
      )}

      {state.kind === 'ready' && support === 'supported' && (
        <div className="reminder-settings">
          <label className="session-done" style={{ color: 'var(--ink)' }} htmlFor={ids.toggle}>
            <input
              id={ids.toggle}
              type="checkbox"
              role="switch"
              checked={state.registered}
              disabled={busy || state.device === null && !validPreferences}
              onChange={(e) => void (e.target.checked ? turnOn(state.publicKey, !!state.device) : state.device && turnOff(state.publicKey, state.device))}
            />
            Reminders on this device
          </label>
          {state.device && !state.connected && <p className="callout">This device’s notification connection needs attention. Repair it to restore your saved choices.</p>}
          <label className="session-done">
            <input type="checkbox" checked={preferences.runCongratulations} disabled={busy} onChange={e => changePreferences({ runCongratulations: e.target.checked })} />
            Run congratulations
          </label>
          <label className="session-done">
            <input type="checkbox" checked={morning} disabled={busy} onChange={e => {
              setMorning(e.target.checked)
              if (state.device) void save(state.publicKey, time, weekAhead, daily, preferences, e.target.checked)
            }} />
            Daily workout reminders
          </label>
          <div className="notification-actions">
            <button type="button" className="button button-quiet" disabled={busy || !state.connected} onClick={() => void sendTest()}>Send test notification</button>
            <button type="button" className="button button-quiet" disabled={busy || !state.device} onClick={() => void turnOn(state.publicKey, true)}>Repair notification connection</button>
          </div>
          <p className="field-help">A test sends to this device now, including during quiet hours. Turn reminders on first. If a test is accepted but does not appear, check Focus and notification settings.</p>
          <div className="field">
            <label className="field-label" htmlFor={ids.time}>
              Morning reminder time
            </label>
            <input
              id={ids.time}
              type="time"
              className="input"
              value={time}
              disabled={busy}
              required
              onChange={(e) => {
                const next = e.target.value
                setTime(next)
                if (state.device && /^\d{2}:\d{2}$/.test(next)) void save(state.publicKey, next, weekAhead, daily)
              }}
            />
          </div>
          {/* Everything else waits behind one disclosure; the defaults suit most runners. */}
          <details className="disclosure notification-more">
            <summary>More options</summary>
            <label className="session-done" htmlFor={ids.daily}>
              <input
                id={ids.daily}
                type="checkbox"
                checked={daily}
                disabled={busy}
                onChange={(e) => {
                  setDaily(e.target.checked)
                  if (state.device) void save(state.publicKey, time, weekAhead, e.target.checked)
                }}
              />
              Include recovery and strength days
            </label>
            <label className="session-done" style={{ color: 'var(--ink)' }} htmlFor={ids.week}>
              <input
                id={ids.week}
                type="checkbox"
                checked={weekAhead}
                disabled={busy}
                onChange={(e) => {
                  setWeekAhead(e.target.checked)
                  if (state.device) void save(state.publicKey, time, e.target.checked, daily)
                }}
              />
              On Mondays, tell me when a new week starts
            </label>
            <fieldset disabled={busy} className="notification-choices">
              <legend>Choose your updates</legend>
              {([
                ['trainingReviews', 'Training adjustments ready to review'],
                ['longRunPreparation', 'Preparation the evening before a long run'],
                ['racePreparation', 'A checklist the evening before race day'],
                ['connectionAlerts', 'Let me know when Strava needs reconnecting'],
              ] as const).map(([key, label]) => (
                <label className="session-done" key={key}>
                  <input type="checkbox" checked={preferences[key]} onChange={e => changePreferences({ [key]: e.target.checked })} />
                  {label}
                </label>
              ))}
              <div className="field">
                <label className="field-label" htmlFor={`${ids.time}-prep`}>Preparation reminder time</label>
                <input id={`${ids.time}-prep`} className="input" type="time" required value={preferences.preparationAt.slice(0, 5)} onChange={e => {
                  if (/^\d{2}:\d{2}$/.test(e.target.value)) changePreferences({ preparationAt: `${e.target.value}:00` })
                }} />
              </div>
              <label className="session-done">
                <input type="checkbox" checked={preferences.quietStart != null} onChange={e => changePreferences(e.target.checked
                  ? { quietStart: '22:00:00', quietEnd: '06:00:00' } : { quietStart: null, quietEnd: null })} />
                Quiet hours
              </label>
              {preferences.quietStart != null && (
                <div className="notification-quiet-times">
                  <label className="field">From
                    <input className="input" type="time" required value={preferences.quietStart.slice(0, 5)} onChange={e => {
                      if (/^\d{2}:\d{2}$/.test(e.target.value)) changePreferences({ quietStart: `${e.target.value}:00` })
                    }} />
                  </label>
                  <label className="field">Until
                    <input className="input" type="time" required value={(preferences.quietEnd ?? '06:00').slice(0, 5)} onChange={e => {
                      if (/^\d{2}:\d{2}$/.test(e.target.value)) changePreferences({ quietEnd: `${e.target.value}:00` })
                    }} />
                  </label>
                </div>
              )}
              <p className="field-help">Updates wait until quiet hours end.</p>
            </fieldset>
          </details>
          <p className="field-help">
            Turning reminders off forgets only this device.
            {notificationsBlocked() && ' Notifications are blocked for Taperday in this browser: allow them in its site settings first.'}
          </p>
        </div>
      )}

      {message && (
        <p className={message.tone === 'done' ? 'callout' : 'field-error'} role={message.tone === 'done' ? 'status' : 'alert'}>
          {message.text}
        </p>
      )}
    </section>
  )
}

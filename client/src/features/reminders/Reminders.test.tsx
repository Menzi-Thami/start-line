import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import { AuthContext, type Auth } from '../../app/auth-context'
import { toBase64Url } from '../../lib/push'
import type { NotificationPreferences, ReminderDevice, Reminders } from '../../lib/types'
import { remindersOff, server } from '../../test/server'
import { RemindersSection } from './Reminders'
import { rememberDevice, rememberedDevice } from './device-binding'

const auth: Auth = {
  enabled: true,
  loading: false,
  account: { id: 'synthetic-account', name: 'Thandi', email: 'thandi@example.com' },
  error: null,
  signIn: () => undefined,
  signUp: () => undefined,
  signOut: () => undefined,
  getToken: () => Promise.resolve('test-token'),
}

const PUBLIC_KEY_BYTES = new Uint8Array(65).fill(7)
PUBLIC_KEY_BYTES[0] = 4
const PUBLIC_KEY = toBase64Url(PUBLIC_KEY_BYTES.buffer)
const ENDPOINT = 'https://fcm.googleapis.com/fcm/send/this-phone'

const available: Reminders = { available: true, publicKey: PUBLIC_KEY, devices: [] }
// This phone's entry, known by the SHA-256 of ENDPOINT as the API works it out (worked out here, not by the app's code).
let thisPhone: ReminderDevice
beforeAll(async () => {
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(ENDPOINT))
  const hash = Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, '0')).join('')
  thisPhone = { id: 'device-1', deviceKey: hash, remindAt: '06:15:00', weekAhead: false, daily: false, morningReminders: true, createdAt: '2026-10-25T08:00:00Z' }
})

/** A browser that can take pushes: a service worker, its push manager and the Notification permission prompt. */
function pushCapableBrowser(permission: NotificationPermission = 'granted', subscribed = false) {
  let current: PushSubscription | null = null
  let endpoint = ENDPOINT
  const unsubscribe = vi.fn(() => {
    current = null
    return Promise.resolve(true)
  })
  const makeSubscription = (key: BufferSource) =>
    ({
      endpoint,
      options: { applicationServerKey: key instanceof Uint8Array ? key.buffer : key, userVisibleOnly: true },
      getKey: (name: PushEncryptionKeyName) => new Uint8Array(name === 'p256dh' ? 65 : 16).fill(1).buffer,
      unsubscribe,
    }) as unknown as PushSubscription
  if (subscribed) current = makeSubscription(PUBLIC_KEY_BYTES)
  const pushManager = {
    getSubscription: vi.fn(() => Promise.resolve(current)),
    subscribe: vi.fn((options: PushSubscriptionOptionsInit) => {
      current = makeSubscription(options.applicationServerKey as BufferSource)
      return Promise.resolve(current)
    }),
  }
  const requestPermission = vi.fn(() => Promise.resolve(permission))
  vi.stubGlobal('PushManager', class {})
  vi.stubGlobal('Notification', { permission, requestPermission })
  Object.defineProperty(navigator, 'serviceWorker', {
    configurable: true,
    value: { getRegistration: () => Promise.resolve({ active: {}, pushManager }) },
  })
  return { pushManager, requestPermission, unsubscribe,
    drop: () => { current = null },
    rotate: () => { endpoint = 'https://web.push.apple.com/rotated-device'; current = makeSubscription(PUBLIC_KEY_BYTES) },
  }
}

function section(reminders: Reminders, offer = false) {
  const puts: unknown[] = []
  const deletes: string[] = []
  server.use(
    http.get('*/api/v1/me/reminders', () => HttpResponse.json(reminders)),
    http.put('*/api/v1/me/reminders/devices', async ({ request }) => {
      const body = (await request.json()) as { remindAt: string; weekAhead: boolean; daily: boolean; preferences?: NotificationPreferences; repairDeviceId?: string }
      puts.push(body)
      return HttpResponse.json({ ...thisPhone, remindAt: body.remindAt, weekAhead: body.weekAhead, daily: body.daily, preferences: body.repairDeviceId ? thisPhone.preferences : body.preferences })
    }),
    http.delete('*/api/v1/me/reminders/devices/:id', ({ params }) => {
      deletes.push(String(params.id))
      return new HttpResponse(null, { status: 204 })
    }),
  )
  const view = render(
    <AuthContext.Provider value={auth}>
      <RemindersSection offer={offer} />
    </AuthContext.Provider>,
  )
  return { ...view, puts, deletes }
}

beforeEach(() => {
  window.localStorage.clear()
  vi.spyOn(window.navigator, 'userAgent', 'get').mockReturnValue('Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 Chrome/141.0 Mobile Safari/537.36')
})

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  Reflect.deleteProperty(navigator, 'serviceWorker')
})

describe('reminders in Account', () => {
  it('explains why notifications are unavailable until push is configured on the server', async () => {
    pushCapableBrowser()
    section(remindersOff)
    expect(await screen.findByText(/Notifications are not available yet/)).toBeInTheDocument()
    expect(screen.queryByRole('switch')).not.toBeInTheDocument()
  })

  it('offers notifications after sign-in without requesting permission until the runner taps', async () => {
    const { requestPermission } = pushCapableBrowser()
    const { puts } = section(available, true)
    const enable = await screen.findByRole('button', { name: 'Enable notifications' })
    expect(requestPermission).not.toHaveBeenCalled()
    const token = vi.spyOn(auth, 'getToken')
    token.mockClear()
    fireEvent.click(enable)
    expect(requestPermission).toHaveBeenCalledOnce()
    expect(token).not.toHaveBeenCalled()
    await waitFor(() => expect(puts).toHaveLength(1))
    expect(screen.queryByRole('button', { name: 'Enable notifications' })).not.toBeInTheDocument()
  })

  it('lets the runner dismiss the offer without asking for permission', async () => {
    const { requestPermission } = pushCapableBrowser()
    const first = section(available, true)
    await userEvent.click(await screen.findByRole('button', { name: 'Not now' }))
    expect(screen.queryByRole('button', { name: 'Enable notifications' })).not.toBeInTheDocument()
    expect(requestPermission).not.toHaveBeenCalled()
    // Home offers it once: a later visit on this device doesn't ask again. Account keeps the setting.
    expect(window.localStorage.getItem('taperday:reminder-offer-dismissed')).not.toBeNull()
    first.unmount()
    const { container } = section(available, true)
    await new Promise((resolve) => setTimeout(resolve, 300))
    expect(container).toBeEmptyDOMElement()
  })

  it('does not offer permission when the server has no push setup', async () => {
    const { requestPermission } = pushCapableBrowser()
    const { container } = section(remindersOff, true)
    await waitFor(() => expect(container).toBeEmptyDOMElement())
    expect(requestPermission).not.toHaveBeenCalled()
  })

  it('is off by default, and turning it on asks permission, subscribes and saves the time chosen', async () => {
    const { pushManager, requestPermission } = pushCapableBrowser()
    const { puts } = section(available)

    const toggle = await screen.findByRole('switch', { name: 'Reminders on this device' })
    expect(toggle).not.toBeChecked()
    expect(screen.getByText('More options', { selector: 'summary' }).closest('details')).not.toHaveAttribute('open')
    expect(screen.getByLabelText('Morning reminder time')).toHaveValue('06:00')
    expect(screen.getByRole('checkbox', { name: 'Include recovery and strength days' })).toBeChecked()
    fireEvent.change(screen.getByLabelText('Morning reminder time'), { target: { value: '06:30' } })
    expect(puts).toHaveLength(0)
    await userEvent.click(toggle)

    await waitFor(() => expect(screen.getByRole('switch', { name: 'Reminders on this device' })).toBeChecked())
    expect(requestPermission).toHaveBeenCalled()
    expect(pushManager.subscribe).toHaveBeenCalledWith({ userVisibleOnly: true, applicationServerKey: PUBLIC_KEY_BYTES })
    expect(puts).toEqual([
      {
        endpoint: ENDPOINT,
        // 65 and 16 bytes of 1s, base64url.
        p256dh: 'AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE',
        auth: 'AQEBAQEBAQEBAQEBAQEBAQ',
        remindAt: '06:30:00',
        weekAhead: true,
        daily: true,
        morningReminders: true,
        preferences: {
          runCongratulations: true, trainingReviews: true, longRunPreparation: true,
          racePreparation: true, connectionAlerts: true, preparationAt: '18:00:00', quietStart: '22:00:00', quietEnd: '06:00:00',
        },
      },
    ])
    expect(screen.getByRole('status')).toHaveTextContent('Reminders are on. Morning reminders are set for around 06:30')
  })

  it('preserves existing choices and saves preparation and quiet-hour preferences', async () => {
    const { requestPermission } = pushCapableBrowser('granted', true)
    const { puts } = section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('switch')).toBeChecked())
    const preparation = screen.getByRole('checkbox', { name: 'Preparation the evening before a long run' })
    expect(preparation).not.toBeChecked()
    expect(screen.getByRole('checkbox', { name: 'Run congratulations' })).toBeChecked()
    expect(screen.getByRole('checkbox', { name: 'Quiet hours' })).not.toBeChecked()
    await userEvent.click(preparation)
    await waitFor(() => expect(puts).toHaveLength(1))
    await waitFor(() => expect(preparation).toBeEnabled())
    await userEvent.click(screen.getByRole('checkbox', { name: 'Quiet hours' }))
    await waitFor(() => expect(puts).toHaveLength(2))
    expect(puts[1]).toMatchObject({ preferences: { longRunPreparation: true, trainingReviews: false, quietStart: '22:00:00', quietEnd: '06:00:00' } })
    expect(requestPermission).not.toHaveBeenCalled()
    expect(screen.queryByRole('checkbox', { name: /missed run/i })).not.toBeInTheDocument()
  })

  it('restores the saved preference after a failed update and lets the runner retry', async () => {
    pushCapableBrowser('granted', true)
    section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('switch')).toBeChecked())
    server.use(http.put('*/api/v1/me/reminders/devices', () => new HttpResponse(null, { status: 503 })))
    const choice = screen.getByRole('checkbox', { name: 'Training adjustments ready to review' })
    await userEvent.click(choice)
    await screen.findByRole('alert')
    expect(choice).not.toBeChecked()
    await waitFor(() => expect(choice).toBeEnabled())
    server.use(http.put('*/api/v1/me/reminders/devices', async ({ request }) => {
      const body = await request.json() as { preferences: NotificationPreferences }
      return HttpResponse.json({ ...thisPhone, preferences: body.preferences })
    }))
    await userEvent.click(choice)
    await waitFor(() => expect(choice).toBeChecked())
    await waitFor(() => expect(choice).toBeEnabled())
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('does not request browser permission after token work when a saved subscription has expired', async () => {
    const { pushManager, requestPermission } = pushCapableBrowser('granted', true)
    const { puts } = section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('switch')).toBeChecked())
    pushManager.getSubscription.mockResolvedValueOnce(null)
    const choice = screen.getByRole('checkbox', { name: 'Training adjustments ready to review' })
    await userEvent.click(choice)
    expect(await screen.findByRole('alert')).toHaveTextContent('reminders have expired')
    expect(requestPermission).not.toHaveBeenCalled()
    expect(puts).toHaveLength(0)
    expect(choice).not.toBeChecked()
  })

  it('knows this device is on, saves a new time or choice straight away, and turning off forgets it', async () => {
    const { unsubscribe } = pushCapableBrowser('granted', true)
    const { puts, deletes } = section({ ...available, devices: [thisPhone] })

    const toggle = await screen.findByRole('switch', { name: 'Reminders on this device' })
    await waitFor(() => expect(toggle).toBeChecked())
    expect(screen.getByLabelText('Morning reminder time')).toHaveValue('06:15')
    expect(screen.getByRole('checkbox', { name: 'On Mondays, tell me when a new week starts' })).not.toBeChecked()

    fireEvent.change(screen.getByLabelText('Morning reminder time'), { target: { value: '05:45' } })
    await waitFor(() => expect(puts).toHaveLength(1))
    expect(puts[0]).toMatchObject({ endpoint: ENDPOINT, remindAt: '05:45:00', weekAhead: false })
    await userEvent.click(screen.getByRole('checkbox', { name: 'On Mondays, tell me when a new week starts' }))
    await waitFor(() => expect(puts).toHaveLength(2))
    expect(puts[1]).toMatchObject({ remindAt: '05:45:00', weekAhead: true })

    await userEvent.click(screen.getByRole('switch', { name: 'Reminders on this device' }))

    await waitFor(() => expect(deletes).toEqual(['device-1']))
    expect(unsubscribe).toHaveBeenCalled()
    expect(screen.getByRole('switch', { name: 'Reminders on this device' })).not.toBeChecked()
    expect(screen.getByRole('status')).toHaveTextContent('Reminders are off, and Taperday has forgotten this device.')
  })

  it('says how to allow notifications when the runner blocks them, and sends nothing', async () => {
    const { pushManager } = pushCapableBrowser('denied')
    const { puts } = section(available)

    await userEvent.click(await screen.findByRole('switch', { name: 'Reminders on this device' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Notifications are blocked for Taperday')
    expect(pushManager.subscribe).not.toHaveBeenCalled()
    expect(puts).toHaveLength(0)
    expect(screen.getByRole('switch', { name: 'Reminders on this device' })).not.toBeChecked()
  })

  it('tells an iPhone in Safari to add Taperday to the home screen first', async () => {
    vi.spyOn(window.navigator, 'userAgent', 'get').mockReturnValue(
      'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Safari/604.1',
    )
    pushCapableBrowser()
    section(available)

    expect(await screen.findByText(/reminders work once Taperday is on your home screen \(iOS 16\.4 or later\)/)).toBeInTheDocument()
    expect(screen.getByText(/On Android and on a computer, they work in the browser/)).toBeInTheDocument()
    expect(screen.queryByRole('switch')).not.toBeInTheDocument()
  })

  it('says so when the browser can’t show notifications at all', async () => {
    section(available)

    expect(await screen.findByText(/This browser can’t show notifications from websites/)).toBeInTheDocument()
    expect(screen.queryByRole('switch')).not.toBeInTheDocument()
  })
})


describe('notification connection recovery', () => {
  it('does not create a second device if the endpoint rotates immediately before saving a preference', async () => {
    const browser = pushCapableBrowser('granted', true)
    const { puts } = section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('switch')).toBeChecked())
    browser.rotate()
    await userEvent.click(screen.getByRole('checkbox', { name: 'Run congratulations' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Repair notification connection')
    expect(puts).toHaveLength(0)
    expect(screen.getByRole('checkbox', { name: 'Run congratulations' })).toBeChecked()
    expect(screen.getByRole('button', { name: 'Send test notification' })).toBeDisabled()
  })

  it('does not restore an opt-out from a stale foreground refresh when browser unsubscribe fails', async () => {
    const browser = pushCapableBrowser('granted', true)
    section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('switch')).toBeChecked())
    let finish!: () => void
    const response = new Promise<void>(resolve => { finish = resolve })
    const refresh = vi.fn(async () => { await response; return HttpResponse.json({ ...available, devices: [thisPhone] }) })
    server.use(http.get('*/api/v1/me/reminders', refresh))
    fireEvent.focus(window)
    await waitFor(() => expect(refresh).toHaveBeenCalledOnce())
    browser.unsubscribe.mockImplementationOnce(() => Promise.resolve(false))
    await userEvent.click(screen.getByRole('switch'))
    await screen.findByRole('status')
    finish()
    await waitFor(() => expect(screen.getByRole('switch')).not.toBeChecked())
    expect(rememberedDevice(auth.account?.id)).toBeNull()
  })

  it('offers a repair on Home when a remembered phone loses its subscription', async () => {
    const browser = pushCapableBrowser('granted', true)
    rememberDevice(auth.account?.id, thisPhone)
    browser.drop()
    const { puts } = section({ ...available, devices: [thisPhone] }, true)
    expect(await screen.findByRole('button', { name: 'Repair notification connection' })).toBeEnabled()
    expect(browser.requestPermission).not.toHaveBeenCalled()
    expect(puts).toHaveLength(0)

    // Someone who doesn't want it isn't asked again on every visit, for a week.
    await userEvent.click(screen.getByRole('button', { name: 'Not now' }))
    expect(screen.queryByRole('region', { name: 'Notification connection' })).not.toBeInTheDocument()
    expect(Date.parse(window.localStorage.getItem('taperday:reminder-repair-snoozed')!)).not.toBeNaN()
  })

  it.each(['missing', 'rotated'])('detects a %s subscription on return and repairs the owned device', async kind => {
    const browser = pushCapableBrowser('granted', true)
    const { puts } = section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('button', { name: 'Send test notification' })).toBeEnabled())
    expect(rememberedDevice(auth.account?.id)?.id).toBe(thisPhone.id)
    if (kind === 'missing') browser.drop()
    else browser.rotate()
    fireEvent.focus(window)
    await screen.findByText(/notification connection needs attention/)
    expect(screen.getByRole('button', { name: 'Send test notification' })).toBeDisabled()
    expect(browser.requestPermission).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Repair notification connection' }))
    expect(browser.requestPermission).toHaveBeenCalledOnce()
    await waitFor(() => expect(puts).toHaveLength(1))
    expect(puts[0]).toMatchObject({ repairDeviceId: thisPhone.id, remindAt: '06:15:00', weekAhead: false, daily: false })
    if (kind === 'rotated') {
      expect(puts[0]).toMatchObject({ endpoint: 'https://web.push.apple.com/rotated-device' })
      expect(browser.unsubscribe).not.toHaveBeenCalled()
    }
    expect(await screen.findByRole('status')).toHaveTextContent('Notification connection repaired')
  })

  it('requires a deliberate tap after server expiry and keeps disabled categories and times', async () => {
    const browser = pushCapableBrowser('granted', true)
    rememberDevice(auth.account?.id, { ...thisPhone, morningReminders: false, preferences: {
      runCongratulations: false, trainingReviews: false, longRunPreparation: false, racePreparation: false,
      connectionAlerts: false, preparationAt: '17:00:00', quietStart: '21:00:00', quietEnd: '07:00:00',
    } })
    const { puts } = section(available)
    await screen.findByText(/notification connection needs attention/)
    expect(screen.getByRole('switch')).not.toBeChecked()
    expect(screen.getByRole('checkbox', { name: 'Run congratulations' })).not.toBeChecked()
    expect(browser.requestPermission).not.toHaveBeenCalled()
    expect(puts).toHaveLength(0)
    await userEvent.click(screen.getByRole('button', { name: 'Repair notification connection' }))
    await waitFor(() => expect(puts).toHaveLength(1))
    expect(puts[0]).toMatchObject({ morningReminders: false, remindAt: '06:15:00', preferences: { runCongratulations: false, quietStart: '21:00:00' } })
    expect(puts[0]).not.toHaveProperty('repairDeviceId')
  })

  it('sends a server-backed test scoped to this device and does not claim display', async () => {
    pushCapableBrowser('granted', true)
    const sent: unknown[] = []
    server.use(http.post('*/api/v1/me/reminders/devices/:id/test', async ({ request, params }) => {
      sent.push({ id: params.id, body: await request.json() })
      return HttpResponse.json({ status: 'Accepted' })
    }))
    section({ ...available, devices: [thisPhone] })
    const test = await screen.findByRole('button', { name: 'Send test notification' })
    await waitFor(() => expect(test).toBeEnabled())
    await userEvent.click(test)
    expect(await screen.findByRole('status')).toHaveTextContent('Acceptance does not confirm it appeared')
    expect(sent).toEqual([{ id: thisPhone.id, body: { deviceKey: thisPhone.deviceKey } }])
  })

  it.each(['SubscriptionExpired', 'ConnectionBroken', 'PushUnavailable'])('handles %s without automatically replaying a test', async status => {
    pushCapableBrowser('granted', true)
    const send = vi.fn(() => HttpResponse.json({ status }))
    server.use(http.post('*/api/v1/me/reminders/devices/:id/test', send))
    section({ ...available, devices: [thisPhone] })
    const test = await screen.findByRole('button', { name: 'Send test notification' })
    await waitFor(() => expect(test).toBeEnabled())
    await userEvent.click(test)
    expect(await screen.findByRole('alert')).toHaveTextContent(status === 'PushUnavailable' ? 'Wait a minute' : 'connection needs repair')
    if (status === 'PushUnavailable') expect(test).toBeEnabled()
    else expect(test).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Repair notification connection' })).toBeEnabled()
    expect(send).toHaveBeenCalledOnce()
  })

  it('clears recovery intent when turned off, including when the subscription is missing', async () => {
    const browser = pushCapableBrowser('granted', true)
    const view = section({ ...available, devices: [thisPhone] })
    await waitFor(() => expect(screen.getByRole('switch')).toBeChecked())
    browser.drop()
    await userEvent.click(screen.getByRole('switch'))
    await screen.findByRole('status')
    expect(rememberedDevice(auth.account?.id)).toBeNull()
    view.unmount()
    section(available)
    await waitFor(() => expect(screen.getByRole('button', { name: 'Repair notification connection' })).toBeDisabled())
  })

  it('does not inherit recovery intent when another account signs in', async () => {
    const browser = pushCapableBrowser('granted', true)
    rememberDevice(auth.account?.id, thisPhone)
    const view = section(available)
    await screen.findByText(/notification connection needs attention/)
    const other: Auth = { ...auth, account: { id: 'other-account', name: 'Other', email: null } }
    view.rerender(<AuthContext.Provider value={other}><RemindersSection /></AuthContext.Provider>)
    await waitFor(() => expect(screen.getByRole('button', { name: 'Repair notification connection' })).toBeDisabled())
    expect(screen.getByRole('switch')).not.toBeChecked()
    expect(browser.requestPermission).not.toHaveBeenCalled()
    expect(view.puts).toHaveLength(0)
  })
})

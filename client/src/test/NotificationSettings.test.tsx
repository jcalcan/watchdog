import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import NotificationSettings from '../components/NotificationSettings'

vi.mock('../push', () => ({
  currentPushState: vi.fn(async () => 'unconfigured'),
  enablePush: vi.fn(async () => 'subscribed'),
  disablePush: vi.fn(async () => 'unsubscribed'),
}))
import { PowerType, type Device, type NotificationPreferences } from '../api/watchdog'

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const defaultPrefs: NotificationPreferences = {
  emailAlertsEnabled: true,
  pushAlertsEnabled: true,
  quietHoursStart: null,
  quietHoursEnd: null,
  quietHoursTimeZone: null,
  minEventTypes: [],
  mutedDeviceIds: [],
  deviceOfflineAlertsEnabled: true,
  lowBatteryThreshold: 20,
  poorSignalAlertsEnabled: false,
  reminderIntervalMinutes: null,
}

const device: Device = {
  id: 'd1',
  ringDeviceId: 'r1',
  name: 'Backdoor',
  kind: null,
  powerType: PowerType.LinePowered,
  lastOnlineState: true,
  lastSeenAt: null,
  latestBatteryPercent: null,
  removedAt: null,
  latestSignalStrength: 'good',
  latestSampledAt: null,
}

afterEach(() => {
  vi.restoreAllMocks()
})

describe('NotificationSettings', () => {
  it('loads current preferences and renders the controls', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(json({ ...defaultPrefs, quietHoursStart: '22:00', quietHoursEnd: '07:00' })) as unknown as typeof fetch

    render(<NotificationSettings devices={[device]} onSessionExpired={() => {}} />)

    // Email toggle + quiet-hours values + a per-device mute row.
    expect(await screen.findByText(/one summary per incident/i)).toBeInTheDocument()
    expect(screen.getByDisplayValue('22:00')).toBeInTheDocument()
    expect(screen.getByDisplayValue('07:00')).toBeInTheDocument()
    expect(screen.getByText('Backdoor')).toBeInTheDocument()
    // Push unconfigured on server: honest unavailable note, email still works.
    expect(await screen.findByText(/not configured on the server yet/i)).toBeInTheDocument()
    expect(screen.getByRole('checkbox', { name: /phone alerts \(web push\)/i })).toBeChecked()
    expect(screen.getByRole('checkbox', { name: /poor signal/i })).not.toBeChecked()
  })

  it('saves edited preferences with the CSRF header and shows a saved state', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(json(defaultPrefs)) // GET
      .mockResolvedValueOnce(json({ ...defaultPrefs, emailAlertsEnabled: false })) // PUT
    globalThis.fetch = fetchMock as unknown as typeof fetch
    document.cookie = 'wd_csrf=csrf-abc'
    const user = userEvent.setup()

    render(<NotificationSettings devices={[]} onSessionExpired={() => {}} />)

    const toggle = await screen.findByRole('checkbox', { name: /one summary per incident/i })
    await user.click(toggle) // turn email off
    await user.click(screen.getByRole('button', { name: /save settings/i }))

    expect(await screen.findByText(/settings saved/i)).toBeInTheDocument()

    const [, putInit] = fetchMock.mock.calls[1]
    expect(fetchMock.mock.calls[1][0]).toContain('/api/notifications')
    expect((putInit as RequestInit).method).toBe('PUT')
    expect((putInit as RequestInit).headers as Record<string, string>).toMatchObject({
      'X-CSRF-Token': 'csrf-abc',
    })
    const sentBody = JSON.parse((putInit as RequestInit).body as string)
    expect(sentBody.emailAlertsEnabled).toBe(false)
  })

  it('shows a validation error when the API rejects the settings', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(json(defaultPrefs)) // GET
      .mockResolvedValueOnce(new Response(null, { status: 400 })) // PUT rejected
    globalThis.fetch = fetchMock as unknown as typeof fetch
    const user = userEvent.setup()

    render(<NotificationSettings devices={[]} onSessionExpired={() => {}} />)
    await user.click(await screen.findByRole('button', { name: /save settings/i }))

    expect(await screen.findByRole('alert')).toHaveTextContent(/not valid/i)
  })

  it('routes to session-expired on 401', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 401 })) as unknown as typeof fetch
    const onSessionExpired = vi.fn()

    render(<NotificationSettings devices={[]} onSessionExpired={onSessionExpired} />)
    await waitFor(() => expect(onSessionExpired).toHaveBeenCalledTimes(1))
  })
})

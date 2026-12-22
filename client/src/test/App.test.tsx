import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import App from '../App'

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

/** Route the mocked fetch by URL so App's several endpoints each get a response. */
function routeFetch(handlers: Record<string, () => Response>) {
  return vi.fn((input: RequestInfo | URL) => {
    const url = String(input)
    for (const key of Object.keys(handlers)) {
      if (url.includes(key)) return Promise.resolve(handlers[key]())
    }
    return Promise.resolve(json({}, 404))
  }) as unknown as typeof fetch
}

afterEach(() => {
  vi.restoreAllMocks()
  window.location.hash = ''
})

function mockDashboard(today: string) {
  globalThis.fetch = routeFetch({
    '/auth/me': () => json({ userId: 'u1', householdId: 'h1' }),
    '/api/ring/link-status': () => json({ state: 'claimed', linkedAt: today, unlinkedAt: null }),
    '/api/onboarding/status': () =>
      json({
        linkState: 'claimed',
        deviceCount: 2,
        pushSubscriptionCount: 1,
        testPushSentAt: today,
        ringLinked: true,
        devicesDiscovered: true,
        phoneAlertsEnabled: true,
        testAlertSent: true,
        complete: true,
      }),
    '/api/devices': () =>
      json([
        { id: 'd1', ringDeviceId: 'r1', name: 'Backdoor', kind: null, powerType: 2, lastOnlineState: true, lastSeenAt: today, latestBatteryPercent: null, removedAt: null, latestSignalStrength: 'poor', latestSampledAt: today, attention: [{ kind: 'PoorSignal', reason: 'Poor signal', since: today, lastSampleAt: today }] },
        { id: 'd2', ringDeviceId: 'r2', name: 'Indoor cam', kind: null, powerType: 2, lastOnlineState: false, lastSeenAt: today, latestBatteryPercent: null, removedAt: null, latestSignalStrength: 'good', latestSampledAt: today },
      ]),
    '/api/alerts': () =>
      json({
        alerts: [
          { id: 'a1', deviceName: 'Backdoor', eventType: 'motion_detected', subType: 'human', eventTimeUtc: today, createdAt: today, groupId: 'g1' },
        ],
        nextCursor: null,
      }),
    '/api/notifications/snoozes': () => json([]),
    '/api/vault/incidents/g1': () =>
      json({
        groupId: 'g1', startedAt: today, endedAt: today,
        alerts: [], timeline: [], notificationStatus: 'sent',
        suppressedReason: null, notificationSentAt: today,
        mediaNote: 'No clip stored.', media: [],
      }),
    '/api/vault/incidents': () =>
      json([
        {
          groupId: 'g1',
          startedAt: today,
          endedAt: today,
          eventCount: 1,
          deviceNames: ['Indoor cam'],
          eventTypes: ['motion_detected'],
          notificationStatus: 'sent',
          suppressedReason: null,
        },
      ]),
    '/api/notifications/health-summary': () =>
      json([{ deviceId: 'd1', deviceName: 'Backdoor', reason: 'Poor signal', since: today, lastSampleAt: today }]),
    '/api/notifications': () =>
      json({
        emailAlertsEnabled: true,
        pushAlertsEnabled: true,
        deviceOfflineAlertsEnabled: true,
        lowBatteryThreshold: 20,
        poorSignalAlertsEnabled: false,
        reminderIntervalMinutes: null,
        quietHoursStart: null,
        quietHoursEnd: null,
        quietHoursTimeZone: null,
        minEventTypes: [],
        mutedDeviceIds: [],
      }),
  })
}

describe('App tabbed dashboard', () => {
  it('Home shows one-glance status, tiles with real counts, and latest incident', async () => {
    const today = new Date().toISOString()
    mockDashboard(today)
    render(<App />)

    expect(await screen.findByText('Watchdog')).toBeInTheDocument()
    expect(await screen.findByText(/ring connected/i)).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Home' })).toBeInTheDocument()

    // Status card + needs-attention pill (offline device + poor signal).
    expect(await screen.findByText('1 device online')).toBeInTheDocument()
    expect(screen.getByText('Needs attention')).toBeInTheDocument()
    expect(screen.getByText(/last alert today/i)).toBeInTheDocument()

    // Silence control with presets.
    expect(screen.getByRole('button', { name: /silence alerts/i })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '30m' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '1h' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '2h' })).toBeInTheDocument()

    // Tiles carry real counts, never invented numbers.
    expect(screen.getByRole('button', { name: /alerts: 1 today/i })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /devices: 1 of 2 online/i })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /vault: 1 reports/i })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /health: 1 needs attention/i })).toBeInTheDocument()

    // Latest incident with View report; onboarding hidden once complete.
    expect(screen.getByText(/indoor cam motion/i)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /view report/i })).toBeInTheDocument()
    expect(screen.queryByText('Finish setup')).not.toBeInTheDocument()

    // Tab bar present with Home current.
    for (const label of ['Home', 'Alerts', 'Devices', 'Vault', 'Settings']) {
      expect(screen.getByRole('button', { name: label })).toBeInTheDocument()
    }
    expect(screen.getByRole('button', { name: 'Home' })).toHaveAttribute('aria-current', 'page')
    expect(screen.getByText(/independent project and is not endorsed by Ring/i)).toBeInTheDocument()
  })

  it('tabs move full sections out of Home', async () => {
    const today = new Date().toISOString()
    mockDashboard(today)
    const user = userEvent.setup()
    render(<App />)
    await screen.findByText('1 device online')

    await user.click(screen.getByRole('button', { name: 'Devices' }))
    expect(screen.getAllByRole('heading', { name: 'Devices' }).length).toBeGreaterThanOrEqual(1)
    expect(await screen.findByText('Needs attention')).toBeInTheDocument()
    expect(screen.getAllByText('Poor signal').length).toBeGreaterThanOrEqual(1)
    expect(screen.queryByRole('button', { name: /silence alerts/i })).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Alerts' }))
    expect(screen.getAllByRole('heading', { name: 'Alerts' }).length).toBeGreaterThanOrEqual(1)
    expect((await screen.findAllByText(/motion · human/i)).length).toBeGreaterThanOrEqual(1)

    await user.click(screen.getByRole('button', { name: 'Settings' }))
    expect(screen.getByRole('heading', { name: 'Settings' })).toBeInTheDocument()
    expect(await screen.findByRole('heading', { name: 'Notifications' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Account' })).toBeInTheDocument()
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Settings' })).toHaveAttribute('aria-current', 'page'),
    )
  })

  it('shows the public landing page at root when not authenticated', async () => {
    globalThis.fetch = routeFetch({
      '/auth/me': () => new Response(null, { status: 401 }),
    })

    render(<App />)
    expect(await screen.findByRole('heading', { name: /one clear alert/i })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /join the founding list/i })).toBeInTheDocument()
  })
})

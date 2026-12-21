import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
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
})

describe('App dashboard shell', () => {
  it('renders the shell, Ring connection status, and summary stats from real data', async () => {
    const today = new Date().toISOString()
    globalThis.fetch = routeFetch({
      '/auth/me': () => json({ userId: 'u1', householdId: 'h1' }),
      '/api/ring/link-status': () => json({ state: 'claimed', linkedAt: today, unlinkedAt: null }),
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
      '/api/vault/incidents': () => json([]),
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

    render(<App />)

    // Top bar wordmark + Ring connection + sign out.
    expect(await screen.findByText('Watchdog')).toBeInTheDocument()
    expect(await screen.findByText(/ring connected/i)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /sign out/i })).toBeInTheDocument()

    // Page title and real summary stats.
    expect(screen.getByRole('heading', { name: 'Dashboard' })).toBeInTheDocument()
    expect(await screen.findByText('Devices online')).toBeInTheDocument()
    // 1 of 2 devices online, derived from the real device list.
    await waitFor(() => expect(screen.getByText('1/2')).toBeInTheDocument())
    expect(screen.getByText('Alerts today')).toBeInTheDocument()
    expect(screen.getByText('Incidents today')).toBeInTheDocument()

    // Health attention summary + device badge surface poor signal.
    expect(await screen.findByText('Needs attention')).toBeInTheDocument()
    expect(screen.getAllByText('Poor signal').length).toBeGreaterThanOrEqual(2)

    // Footer disclaimer always present.
    expect(screen.getByText(/independent project and is not endorsed by Ring/i)).toBeInTheDocument()
  })

  it('shows the sign-in screen when not authenticated', async () => {
    globalThis.fetch = routeFetch({
      '/auth/me': () => new Response(null, { status: 401 }),
    })

    render(<App />)
    expect(await screen.findByRole('button', { name: /send sign-in code/i })).toBeInTheDocument()
  })
})

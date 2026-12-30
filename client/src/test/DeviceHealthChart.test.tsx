import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import DeviceHealthChart from '../components/DeviceHealthChart'
import { PowerType, type DeviceHistory } from '../api/watchdog'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

afterEach(() => {
  vi.restoreAllMocks()
})

describe('DeviceHealthChart signal + battery honesty', () => {
  it('shows a line-powered note and no battery series when there is no battery data', async () => {
    const history: DeviceHistory = {
      battery: [], // line-powered device reports no battery
      online: [{ sampledAt: '2026-12-20T00:00:00Z', online: true }],
      signal: [{ sampledAt: '2026-12-20T00:00:00Z', value: 'good' }],
    }
    globalThis.fetch = vi.fn().mockResolvedValue(jsonResponse(history)) as unknown as typeof fetch

    render(
      <DeviceHealthChart deviceId="d1" deviceName="Driveway" powerType={PowerType.LinePowered} onSessionExpired={() => {}} />,
    )

    expect(
      await screen.findByText(/line-powered and reports no battery/i),
    ).toBeInTheDocument()
  })


  it('does not call an unknown-power device line-powered', async () => {
    const history: DeviceHistory = {
      battery: [],
      online: [{ sampledAt: '2026-12-20T00:00:00Z', online: true }],
      signal: [],
    }
    globalThis.fetch = vi.fn().mockResolvedValue(jsonResponse(history)) as unknown as typeof fetch
    render(
      <DeviceHealthChart deviceId="d1" deviceName="Front Door" powerType={PowerType.Unknown} onSessionExpired={() => {}} />,
    )
    expect(await screen.findByText(/Ring does not report battery level for cameras/i)).toBeInTheDocument()
    expect(screen.queryByText(/line-powered/i)).not.toBeInTheDocument()
  })

  it('battery-power device with no reading says not reported by Ring, never line-powered', async () => {
    const history: DeviceHistory = {
      battery: [],
      online: [{ sampledAt: '2026-12-23T00:00:00Z', online: true }],
      signal: [],
    }
    globalThis.fetch = vi.fn().mockResolvedValue(jsonResponse(history)) as unknown as typeof fetch
    render(
      <DeviceHealthChart deviceId="d1" deviceName="Front Door" powerType={PowerType.Battery} onSessionExpired={() => {}} />,
    )
    expect(await screen.findByText(/Ring does not report battery level for cameras/i)).toBeInTheDocument()
    expect(screen.queryByText(/line-powered/i)).not.toBeInTheDocument()
  })

  it('renders signal as labeled categorical text, not a numeric value', async () => {
    const history: DeviceHistory = {
      battery: [{ sampledAt: '2026-12-20T00:00:00Z', batteryPercent: 80 }],
      online: [{ sampledAt: '2026-12-20T00:00:00Z', online: true }],
      signal: [
        { sampledAt: '2026-12-20T00:00:00Z', value: 'good' },
        { sampledAt: '2026-12-20T01:00:00Z', value: 'weird-new-value' },
      ],
    }
    globalThis.fetch = vi.fn().mockResolvedValue(jsonResponse(history)) as unknown as typeof fetch

    render(
      <DeviceHealthChart deviceId="d1" deviceName="Front Door" onSessionExpired={() => {}} />,
    )

    // Known category shown by its label; unknown value shown verbatim (never coerced).
    expect(await screen.findByText('good')).toBeInTheDocument()
    expect(screen.getByText('weird-new-value')).toBeInTheDocument()
    // Signal list is newest first even when the API sends oldest first.
    const rows = document.querySelectorAll('.wd-signal-row .wd-signal-value')
    expect([...rows].map((r) => r.textContent)).toEqual(['weird-new-value', 'good'])
    // The line-powered note must NOT appear when battery data exists.
    expect(screen.queryByText(/line-powered and reports no battery/i)).not.toBeInTheDocument()
  })

  it('shows the empty state when there is no health data at all', async () => {
    const history: DeviceHistory = { battery: [], online: [], signal: [] }
    globalThis.fetch = vi.fn().mockResolvedValue(jsonResponse(history)) as unknown as typeof fetch

    render(
      <DeviceHealthChart deviceId="d1" deviceName="Nothing" onSessionExpired={() => {}} />,
    )
    expect(await screen.findByText(/no health samples recorded yet/i)).toBeInTheDocument()
  })
})

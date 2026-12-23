import { afterEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import DeviceList from '../components/DeviceList'
import { LinkState, PowerType, type Device } from '../api/watchdog'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const batteryDevice: Device = {
  id: 'd1',
  ringDeviceId: 'ring-1',
  name: 'Front Door',
  kind: 'doorbell',
  powerType: PowerType.Battery,
  lastOnlineState: true,
  lastSeenAt: '2024-01-01T00:00:00Z',
  latestBatteryPercent: 72,
  removedAt: null,
  latestSignalStrength: 'good',
  latestSampledAt: '2024-01-01T00:00:00Z',
}

const removedLinePowered: Device = {
  id: 'd2',
  ringDeviceId: 'ring-2',
  name: 'Garage Cam',
  kind: 'camera',
  powerType: PowerType.LinePowered,
  lastOnlineState: false,
  lastSeenAt: '2024-01-01T00:00:00Z',
  latestBatteryPercent: null,
  removedAt: '2024-02-01T00:00:00Z',
  latestSignalStrength: null,
  latestSampledAt: null,
}

afterEach(() => {
  vi.restoreAllMocks()
})

describe('DeviceList (R2/R3)', () => {
  it('renders power-type label, battery, null battery as "Not reported", and the Removed badge', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse([batteryDevice, removedLinePowered])) as unknown as typeof fetch

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={() => {}}
      />,
    )

    expect(await screen.findByText('Front Door')).toBeInTheDocument()
    expect(screen.getByText('Garage Cam')).toBeInTheDocument()
    // Derived power-type labels (rendered as the Power stat value).
    expect(screen.getByText('Line-powered')).toBeInTheDocument()
    // Battery value present, and null battery + null signal render as "Not reported".
    expect(screen.getByText('72%')).toBeInTheDocument()
    expect(screen.getAllByText('Not reported').length).toBeGreaterThanOrEqual(1)
    // Removed badge only on the removed device.
    expect(screen.getByText('Removed')).toBeInTheDocument()
    // Latest signal from the DTO (the known categorical value).
    expect(screen.getByText('good')).toBeInTheDocument()
    // Online pills: one online, one offline.
    expect(screen.getByText('online')).toBeInTheDocument()
    expect(screen.getByText('offline')).toBeInTheDocument()
  })

  it('shows honest checking state for a newly discovered device', async () => {
    const pending = { ...batteryDevice, lastOnlineState: null, latestBatteryPercent: null, latestSignalStrength: null, latestSampledAt: null }
    globalThis.fetch = vi.fn().mockResolvedValue(jsonResponse([pending])) as unknown as typeof fetch
    render(<DeviceList selectedDeviceId={null} onSelect={() => {}} onSessionExpired={() => {}} />)
    expect(await screen.findByText('checking health')).toBeInTheDocument()
    expect(screen.getAllByText('checking…')).toHaveLength(2)
  })

  it('shows the empty state when there are no devices', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse([])) as unknown as typeof fetch

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={() => {}}
      />,
    )

    expect(await screen.findByText(/no devices found yet/i)).toBeInTheDocument()
  })

  it('does not tell a connected household with no devices to link again', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse([])) as unknown as typeof fetch

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={() => {}}
        linkState={LinkState.Claimed}
      />,
    )

    // Connected-but-empty copy points at refreshing, never relinking.
    expect(
      await screen.findByText(/try refresh devices to pull them from ring/i),
    ).toBeInTheDocument()
    expect(screen.queryByText(/link a ring account/i)).not.toBeInTheDocument()
  })

  it('refreshes devices via the button and shows a success count with no duplicates', async () => {
    // First call: GET /api/devices (empty). Second call: POST /api/devices/refresh
    // returns the discovered devices.
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([]))
      .mockResolvedValueOnce(jsonResponse([batteryDevice, removedLinePowered]))
    globalThis.fetch = fetchMock as unknown as typeof fetch
    // The refresh call echoes the CSRF cookie.
    document.cookie = 'wd_csrf=csrf-xyz'

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={() => {}}
        linkState={LinkState.Claimed}
      />,
    )

    const button = await screen.findByRole('button', { name: /refresh devices/i })
    fireEvent.click(button)

    // The discovered (non-removed) device renders, and the success note reports
    // the active count — one device, since the other is marked removed.
    expect(await screen.findByText('Front Door')).toBeInTheDocument()
    expect(screen.getByText(/1 device found\./i)).toBeInTheDocument()

    // The POST went to the refresh endpoint with the CSRF header.
    const [, refreshInit] = fetchMock.mock.calls[1]
    expect(fetchMock.mock.calls[1][0]).toContain('/api/devices/refresh')
    expect(refreshInit.method).toBe('POST')
    expect(refreshInit.headers['X-CSRF-Token']).toBe('csrf-xyz')
  })

  it('shows an error note when refresh fails', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([]))
      .mockResolvedValueOnce(new Response(null, { status: 409 }))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={() => {}}
        linkState={LinkState.Claimed}
      />,
    )

    fireEvent.click(await screen.findByRole('button', { name: /refresh devices/i }))
    expect(await screen.findByRole('alert')).toHaveTextContent(/reconnect/i)
  })

  it('shows a try-again (not reconnect) note when refresh is temporarily unavailable', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([]))
      .mockResolvedValueOnce(new Response(null, { status: 503 }))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={() => {}}
        linkState={LinkState.Claimed}
      />,
    )

    fireEvent.click(await screen.findByRole('button', { name: /refresh devices/i }))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent(/temporarily unavailable/i)
    expect(alert).not.toHaveTextContent(/reconnect/i)
  })

  it('routes to the session-expired handler when the API returns 401', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 401 })) as unknown as typeof fetch
    const onSessionExpired = vi.fn()

    render(
      <DeviceList
        selectedDeviceId={null}
        onSelect={() => {}}
        onSessionExpired={onSessionExpired}
      />,
    )

    await waitFor(() => expect(onSessionExpired).toHaveBeenCalledTimes(1))
  })
  it('owner sets Wired power source and card updates to wired', async () => {
    const indoor = {
      ...batteryDevice, id: 'd3', name: 'Indoor cam', kind: 'camera',
      powerType: PowerType.Unknown, ringPowerType: PowerType.Unknown,
      manualPowerType: null, latestBatteryPercent: null,
    }
    const wired = { ...indoor, powerType: PowerType.LinePowered, manualPowerType: PowerType.LinePowered }
    globalThis.fetch = vi.fn()
      .mockResolvedValueOnce(jsonResponse([indoor]))
      .mockResolvedValueOnce(jsonResponse([wired])) as unknown as typeof fetch
    render(<DeviceList selectedDeviceId={null} onSelect={() => {}} onSessionExpired={() => {}} />)
    const select = await screen.findByLabelText(/power source for indoor cam/i)
    expect(screen.getByText('Unknown')).toBeInTheDocument()
    fireEvent.change(select, { target: { value: 'wired' } })
    expect(await screen.findByText(/line-powered \(set by you\)/i)).toBeInTheDocument()
    expect(screen.getAllByText('Wired').length).toBeGreaterThanOrEqual(2)
    const [, init] = (globalThis.fetch as unknown as ReturnType<typeof vi.fn>).mock.calls[1]
    expect(init.method).toBe('PUT')
    expect(JSON.parse(init.body)).toEqual({ source: 'wired' })
  })

})

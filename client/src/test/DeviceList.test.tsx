import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import DeviceList from '../components/DeviceList'
import { PowerType, type Device } from '../api/watchdog'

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
  it('renders power-type label, battery, null battery as "—", and the Removed badge', async () => {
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
    // Derived power-type labels.
    expect(screen.getByText('Battery')).toBeInTheDocument()
    expect(screen.getByText('Line-powered')).toBeInTheDocument()
    // Battery value present, and null battery renders as "—".
    expect(screen.getByText(/Battery: 72%/)).toBeInTheDocument()
    expect(screen.getByText(/Battery: —/)).toBeInTheDocument()
    // Removed badge only on the removed device.
    expect(screen.getByText('Removed')).toBeInTheDocument()
    // Latest signal from the DTO, and "—" when no sample exists.
    expect(screen.getByText(/Signal: good/)).toBeInTheDocument()
    expect(screen.getByText(/Signal: —/)).toBeInTheDocument()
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

    expect(await screen.findByText(/no devices yet/i)).toBeInTheDocument()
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
})

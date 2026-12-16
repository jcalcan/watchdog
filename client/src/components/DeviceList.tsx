import { useEffect, useState } from 'react'
import {
  fetchDevices,
  isRemoved,
  isSessionExpired,
  powerTypeLabel,
  type Device,
} from '../api/watchdog'

interface DeviceListProps {
  selectedDeviceId: string | null
  onSelect: (device: Device) => void
  /** Called when a data call returns 401 so the app can route to sign-in. */
  onSessionExpired: () => void
}

/** Battery label, or "—" when the device reports no battery reading. */
function batteryLabel(percent: number | null): string {
  return percent == null ? '—' : `${percent}%`
}

/**
 * Latest signal label as text. The Device DTO does not carry a signal field,
 * so there is no per-row value to show yet; the signal series lives on the
 * /history endpoint (rendered by the health chart).
 *
 * TODO: show a real latest-signal value here once the backend adds it to the
 * device list DTO (e.g. a `latestSignal` field). Until then show "—".
 */
function signalLabel(): string {
  return '—'
}

/**
 * Health Guardian device list (R2/R3). Loads /api/devices on mount and renders
 * each device with its name, derived power-type label, online state, latest
 * battery (or "—" when null), latest signal as text, and a "Removed" badge when
 * removedAt is set. Shows loading, empty, and error states; a 401 routes the
 * app back to sign-in via onSessionExpired.
 */
export function DeviceList({
  selectedDeviceId,
  onSelect,
  onSessionExpired,
}: DeviceListProps) {
  const [devices, setDevices] = useState<Device[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    setError(null)
    fetchDevices(controller.signal)
      .then((loaded) => {
        setDevices(loaded)
        setLoading(false)
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) {
          return
        }
        if (isSessionExpired(err)) {
          onSessionExpired()
          return
        }
        setError(err instanceof Error ? err.message : 'Failed to load devices.')
        setLoading(false)
      })
    return () => controller.abort()
  }, [onSessionExpired])

  if (loading) {
    return <p className="wd-status">Loading devices…</p>
  }
  if (error) {
    return <p className="wd-status wd-error">Could not load devices: {error}</p>
  }
  if (devices.length === 0) {
    return (
      <p className="wd-status">
        No devices yet. Link a Ring account and run discovery.
      </p>
    )
  }

  return (
    <ul className="wd-device-list">
      {devices.map((device) => {
        const online = device.lastOnlineState
        const badgeClass =
          online == null
            ? 'wd-badge wd-badge-unknown'
            : online
              ? 'wd-badge wd-badge-online'
              : 'wd-badge wd-badge-offline'
        const badgeText = online == null ? 'unknown' : online ? 'online' : 'offline'
        const isSelected = device.id === selectedDeviceId
        const removed = isRemoved(device)

        return (
          <li key={device.id}>
            <button
              type="button"
              className={isSelected ? 'wd-device wd-device-selected' : 'wd-device'}
              aria-pressed={isSelected}
              onClick={() => onSelect(device)}
            >
              <span className="wd-device-name">
                {device.name}
                {removed ? (
                  <span className="wd-badge wd-badge-removed">Removed</span>
                ) : null}
              </span>
              <span className={badgeClass}>{badgeText}</span>
              <span className="wd-device-power">
                {powerTypeLabel(device.powerType)}
              </span>
              <span className="wd-device-battery">
                Battery: {batteryLabel(device.latestBatteryPercent)}
              </span>
              <span className="wd-device-signal">Signal: {signalLabel()}</span>
            </button>
          </li>
        )
      })}
    </ul>
  )
}

export default DeviceList

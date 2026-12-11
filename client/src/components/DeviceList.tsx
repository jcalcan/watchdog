import { useEffect, useState } from 'react'
import { fetchDevices, powerTypeLabel, type Device } from '../api/watchdog'

interface DeviceListProps {
  selectedDeviceId: string | null
  onSelect: (device: Device) => void
}

/** Battery label, or "n/a" when the device reports no battery reading. */
function batteryLabel(percent: number | null): string {
  return percent == null ? 'n/a' : `${percent}%`
}

/**
 * Health Guardian device list. Loads /api/devices on mount and renders each
 * device with its name, kind, online/offline badge and latest battery.
 * Selecting a device drives the health chart in the parent.
 */
export function DeviceList({ selectedDeviceId, onSelect }: DeviceListProps) {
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
        setError(err instanceof Error ? err.message : 'Failed to load devices.')
        setLoading(false)
      })
    return () => controller.abort()
  }, [])

  if (loading) {
    return <p className="wd-status">Loading devices…</p>
  }
  if (error) {
    return <p className="wd-status wd-error">Could not load devices: {error}</p>
  }
  if (devices.length === 0) {
    return <p className="wd-status">No devices yet. Link a Ring account and run discovery.</p>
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

        return (
          <li key={device.id}>
            <button
              type="button"
              className={isSelected ? 'wd-device wd-device-selected' : 'wd-device'}
              aria-pressed={isSelected}
              onClick={() => onSelect(device)}
            >
              <span className="wd-device-name">{device.name}</span>
              <span className="wd-device-kind">{device.kind ?? 'unknown'}</span>
              <span className="wd-device-power">{powerTypeLabel(device.powerType)}</span>
              <span className={badgeClass}>{badgeText}</span>
              <span className="wd-device-battery">
                Battery: {batteryLabel(device.latestBatteryPercent)}
              </span>
            </button>
          </li>
        )
      })}
    </ul>
  )
}

export default DeviceList

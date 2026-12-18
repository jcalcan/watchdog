import { useEffect, useState } from 'react'
import {
  fetchDevices,
  isRemoved,
  isSessionExpired,
  LinkState,
  powerTypeLabel,
  refreshDevices,
  type Device,
  type LinkState as LinkStateType,
} from '../api/watchdog'

interface DeviceListProps {
  selectedDeviceId: string | null
  onSelect: (device: Device) => void
  /** Called when a data call returns 401 so the app can route to sign-in. */
  onSessionExpired: () => void
  /**
   * The household's Ring link state, so the empty state reads correctly: a
   * CONNECTED household with no devices must NOT be told to "link again".
   */
  linkState?: LinkStateType | null
}

/** Battery label, or "—" when the device reports no battery reading. */
function batteryLabel(percent: number | null): string {
  return percent == null ? '—' : `${percent}%`
}

/**
 * Latest signal label as text, from the device's newest health sample. Ring
 * reports signal strength as a qualitative string (e.g. "good"); "—" when no
 * sample exists yet.
 */
function signalLabel(value: string | null | undefined): string {
  return value == null || value === '' ? '—' : value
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
  linkState,
}: DeviceListProps) {
  const [devices, setDevices] = useState<Device[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  // Refresh devices button state: idle while nothing is in flight, refreshing
  // while the POST runs, then a transient success/error note.
  const [refreshing, setRefreshing] = useState(false)
  const [refreshNote, setRefreshNote] = useState<string | null>(null)
  const [refreshError, setRefreshError] = useState<string | null>(null)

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

  async function handleRefresh() {
    setRefreshing(true)
    setRefreshNote(null)
    setRefreshError(null)
    try {
      const loaded = await refreshDevices()
      setDevices(loaded)
      const active = loaded.filter((d) => !isRemoved(d)).length
      setRefreshNote(
        active === 1 ? '1 device found.' : `${active} devices found.`,
      )
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setRefreshError(
        err instanceof Error ? err.message : 'Could not refresh devices.',
      )
    } finally {
      setRefreshing(false)
    }
  }

  // The Refresh devices control is available whenever the list is loaded, so a
  // connected household stuck with zero devices can self-serve a rediscovery.
  const refreshControl = (
    <div className="wd-device-actions">
      <button
        type="button"
        className="wd-refresh-devices"
        onClick={handleRefresh}
        disabled={refreshing}
        aria-busy={refreshing}
      >
        {refreshing ? 'Refreshing…' : 'Refresh devices'}
      </button>
      {refreshNote ? (
        <span className="wd-status wd-refresh-note" role="status">
          {refreshNote}
        </span>
      ) : null}
      {refreshError ? (
        <span className="wd-status wd-error wd-refresh-error" role="alert">
          {refreshError}
        </span>
      ) : null}
    </div>
  )

  if (loading) {
    return <p className="wd-status">Loading devices…</p>
  }
  if (error) {
    return <p className="wd-status wd-error">Could not load devices: {error}</p>
  }
  if (devices.length === 0) {
    // A connected household (link claimed) with no devices is NOT told to link
    // again; it is prompted to refresh discovery instead. Only an unlinked
    // household is pointed at linking.
    const connected =
      linkState === LinkState.Claimed || linkState === LinkState.Awaiting
    return (
      <div>
        <p className="wd-status">
          {connected
            ? 'No devices found yet. Try Refresh devices to pull them from Ring.'
            : 'No devices yet. Link a Ring account to start discovery.'}
        </p>
        {refreshControl}
      </div>
    )
  }

  return (
    <>
      {refreshControl}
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
              <span className="wd-device-signal">Signal: {signalLabel(device.latestSignalStrength)}</span>
            </button>
          </li>
        )
      })}
      </ul>
    </>
  )
}

export default DeviceList

import { useEffect, useState } from 'react'
import {
  fetchDevices,
  isRemoved,
  isSessionExpired,
  LinkState,
  refreshDevices,
  setDevicePowerSource,
  type Device,
  type PowerSourceChoice,
  type LinkState as LinkStateType,
} from '../api/watchdog'
import DeviceCard from './DeviceCard'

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
  /** Lifts the loaded devices so the parent can derive summary stats. */
  onDevicesChange?: (devices: Device[]) => void
}

/**
 * Health Guardian device grid. Loads /api/devices on mount and renders each
 * device as a card (name, online pill, battery, signal, power type, selected
 * state). Includes a Refresh devices button with loading/success/error, and
 * empty/loading/error states. A 401 routes the app back to sign-in.
 */
export function DeviceList({
  selectedDeviceId,
  onSelect,
  onSessionExpired,
  linkState,
  onDevicesChange,
}: DeviceListProps) {
  const [devices, setDevices] = useState<Device[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  const [refreshing, setRefreshing] = useState(false)
  const [refreshNote, setRefreshNote] = useState<string | null>(null)
  const [refreshError, setRefreshError] = useState<string | null>(null)

  function publish(next: Device[]) {
    setDevices(next)
    onDevicesChange?.(next)
  }

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    setError(null)
    fetchDevices(controller.signal)
      .then((loaded) => {
        if (controller.signal.aborted) return
        setDevices(loaded)
        onDevicesChange?.(loaded)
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
    // onDevicesChange intentionally omitted: parent passes a stable callback.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [onSessionExpired])

  async function handleRefresh() {
    setRefreshing(true)
    setRefreshNote(null)
    setRefreshError(null)
    try {
      const loaded = await refreshDevices()
      publish(loaded)
      const active = loaded.filter((d) => !isRemoved(d)).length
      setRefreshNote(active === 1 ? '1 device found.' : `${active} devices found.`)
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setRefreshError(err instanceof Error ? err.message : 'Could not refresh devices.')
    } finally {
      setRefreshing(false)
    }
  }

  async function handlePowerSource(device: Device, source: PowerSourceChoice) {
    try {
      publish(await setDevicePowerSource(device.id, source))
    } catch (err: unknown) {
      if (isSessionExpired(err)) onSessionExpired()
      throw err
    }
  }

  const refreshControl = (
    <div className="wd-device-actions">
      <button
        type="button"
        className="wd-btn wd-btn-secondary wd-refresh-devices"
        onClick={handleRefresh}
        disabled={refreshing}
        aria-busy={refreshing}
      >
        {refreshing ? 'Refreshing…' : 'Refresh devices'}
      </button>
      {refreshNote ? (
        <span className="wd-state wd-refresh-note" role="status">
          {refreshNote}
        </span>
      ) : null}
      {refreshError ? (
        <span className="wd-state wd-state-error wd-refresh-error" role="alert">
          {refreshError}
        </span>
      ) : null}
    </div>
  )

  if (loading) {
    return <p className="wd-state wd-state-loading">Loading devices…</p>
  }
  if (error) {
    return <p className="wd-state wd-state-error">Could not load devices: {error}</p>
  }
  if (devices.length === 0) {
    const connected = linkState === LinkState.Claimed || linkState === LinkState.Awaiting
    return (
      <div>
        <div className="wd-state wd-state-empty">
          <p className="wd-state-title">No devices found yet</p>
          <p className="wd-state-sub">
            {connected
              ? 'Try Refresh devices to pull them from Ring.'
              : 'Link a Ring account to start discovery.'}
          </p>
        </div>
        {refreshControl}
      </div>
    )
  }

  return (
    <>
      {refreshControl}
      <ul className="wd-device-grid">
        {devices.map((device) => (
          <li key={device.id}>
            <DeviceCard
              device={device}
              selected={device.id === selectedDeviceId}
              onSelect={onSelect}
              onPowerSourceChange={handlePowerSource}
            />
          </li>
        ))}
      </ul>
    </>
  )
}

export default DeviceList

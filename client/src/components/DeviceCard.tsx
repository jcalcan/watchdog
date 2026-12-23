import {
  isRemoved,
  powerTypeLabel,
  type Device,
} from '../api/watchdog'
import StatusPill from './StatusPill'

interface DeviceCardProps {
  device: Device
  selected: boolean
  onSelect: (device: Device) => void
}

function batteryLabel(percent: number | null): string {
  return percent == null ? 'Not reported' : `${percent}%`
}

function signalLabel(value: string | null | undefined): string {
  return value == null || value === '' ? 'Not reported' : value
}

/**
 * One device = one card in the responsive grid. Shows the device name, an
 * online pill (status dot), latest battery and signal, power type, and a
 * "Removed" badge when applicable. Selecting it loads its health history. The
 * whole card is a button so it is keyboard-accessible with a visible focus ring.
 */
export function DeviceCard({ device, selected, onSelect }: DeviceCardProps) {
  const online = device.lastOnlineState
  const removed = isRemoved(device)
  const tone = online == null ? 'neutral' : online ? 'ok' : 'danger'
  const onlineText = online == null ? (removed ? 'unknown' : 'checking health') : online ? 'online' : 'offline'

  return (
    <button
      type="button"
      className={selected ? 'wd-device-card wd-device-card-selected' : 'wd-device-card'}
      aria-pressed={selected}
      onClick={() => onSelect(device)}
    >
      <div className="wd-device-card-top">
        <span className="wd-device-card-name">
          {device.name}
          {removed ? <StatusPill tone="warn">Removed</StatusPill> : null}
          {(device.attention ?? []).map((a) => (
            <StatusPill key={a.kind} tone="warn">{a.reason}</StatusPill>
          ))}
        </span>
        <StatusPill tone={tone} dot>
          {onlineText}
        </StatusPill>
      </div>
      <dl className="wd-device-card-stats">
        <div>
          <dt>Battery</dt>
          <dd>{!removed && device.latestSampledAt == null ? 'checking…' : batteryLabel(device.latestBatteryPercent)}</dd>
        </div>
        <div>
          <dt>Signal</dt>
          <dd>{!removed && device.latestSampledAt == null ? 'checking…' : signalLabel(device.latestSignalStrength)}</dd>
        </div>
        <div>
          <dt>Power</dt>
          <dd>{powerTypeLabel(device.powerType)}</dd>
        </div>
      </dl>
    </button>
  )
}

export default DeviceCard

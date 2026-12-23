import { useState } from 'react'
import {
  isRemoved,
  powerTypeLabel,
  PowerType,
  type Device,
  type PowerSourceChoice,
} from '../api/watchdog'
import StatusPill from './StatusPill'

interface DeviceCardProps {
  device: Device
  selected: boolean
  onSelect: (device: Device) => void
  onPowerSourceChange?: (device: Device, source: PowerSourceChoice) => Promise<void>
}

function batteryLabel(device: Device): string {
  if (device.powerType === PowerType.LinePowered) return 'Wired'
  return device.latestBatteryPercent == null
    ? 'Not reported'
    : `${device.latestBatteryPercent}%`
}

function signalLabel(value: string | null | undefined): string {
  return value == null || value === '' ? 'Not reported' : value
}

function choiceOf(device: Device): PowerSourceChoice {
  if (device.manualPowerType === PowerType.Battery) return 'battery'
  if (device.manualPowerType === PowerType.LinePowered) return 'wired'
  return 'auto'
}

/**
 * One device card: select button (name, online pill, battery/signal/power)
 * plus owner power-source selector. Ring does not report power for cameras
 * and doorbells, so Auto can honestly stay Unknown until the owner sets
 * Battery or Wired. Effective power drives card and chart consistently.
 */
export function DeviceCard({ device, selected, onSelect, onPowerSourceChange }: DeviceCardProps) {
  const online = device.lastOnlineState
  const removed = isRemoved(device)
  const tone = online == null ? 'neutral' : online ? 'ok' : 'danger'
  const onlineText = online == null ? (removed ? 'unknown' : 'checking health') : online ? 'online' : 'offline'
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const choice = choiceOf(device)
  const autoHint = device.ringPowerType != null && device.ringPowerType !== PowerType.Unknown
    ? `Auto (Ring: ${powerTypeLabel(device.ringPowerType)})`
    : 'Auto (Ring does not report)'

  async function handleChange(next: PowerSourceChoice) {
    if (!onPowerSourceChange) return
    setSaving(true)
    setError(null)
    try {
      await onPowerSourceChange(device, next)
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : 'Could not save power source.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <div className={selected ? 'wd-device-card wd-device-card-selected' : 'wd-device-card'}>
      <button
        type="button"
        className="wd-device-card-main"
        aria-pressed={selected}
        onClick={() => onSelect(device)}
      >
        <span className="wd-device-card-top">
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
        </span>
        <dl className="wd-device-card-stats">
          <div>
            <dt>Battery</dt>
            <dd>{!removed && device.latestSampledAt == null && device.powerType !== PowerType.LinePowered ? 'checking…' : batteryLabel(device)}</dd>
          </div>
          <div>
            <dt>Signal</dt>
            <dd>{!removed && device.latestSampledAt == null ? 'checking…' : signalLabel(device.latestSignalStrength)}</dd>
          </div>
          <div>
            <dt>Power</dt>
            <dd>{powerTypeLabel(device.powerType)}{device.manualPowerType != null ? ' (set by you)' : ''}</dd>
          </div>
        </dl>
      </button>
      {!removed && onPowerSourceChange ? (
        <label className="wd-device-power-source">
          <span>Power source</span>
          <select
            aria-label={`Power source for ${device.name}`}
            value={choice}
            disabled={saving}
            onChange={(e) => void handleChange(e.target.value as PowerSourceChoice)}
          >
            <option value="auto">{autoHint}</option>
            <option value="battery">Battery</option>
            <option value="wired">Wired</option>
          </select>
          {saving ? <span role="status">Saving…</span> : null}
          {error ? <span role="alert" className="wd-state-error">{error}</span> : null}
        </label>
      ) : null}
    </div>
  )
}

export default DeviceCard

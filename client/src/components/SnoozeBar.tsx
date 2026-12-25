import { useCallback, useEffect, useState } from 'react'
import {
  cancelSnooze,
  fetchSnoozes,
  isRemoved,
  isSessionExpired,
  startSnooze,
  type Device,
  type Snooze,
} from '../api/watchdog'
import StatusPill from './StatusPill'
import Icon from './Icons'

const PRESETS = [
  { label: '30m', minutes: 30 },
  { label: '1h', minutes: 60 },
  { label: '2h', minutes: 120 },
]

/** "42m left" / "1h 5m left" countdown to a snooze end. */
export function remainingLabel(endsAt: string, now: number): string {
  const mins = Math.max(0, Math.ceil((new Date(endsAt).getTime() - now) / 60000))
  if (mins < 60) return `${mins}m left`
  const h = Math.floor(mins / 60)
  const m = mins % 60
  return m === 0 ? `${h}h left` : `${h}h ${m}m left`
}

interface SnoozeBarProps {
  devices: Device[]
  onSessionExpired: () => void
  /** 'home' = compact silence-all control for the Home tab; 'full' = per-device card. */
  variant?: 'home' | 'full'
}

/**
 * Snooze controls: silence all devices or one device for 30m/1h/2h/custom
 * (bounded 1 minute to 24 hours), with visible active state, countdown, and
 * resume-now. Alerts still record while snoozed; only delivery pauses.
 */
export function SnoozeBar({ devices, onSessionExpired, variant = 'full' }: SnoozeBarProps) {
  const [snoozes, setSnoozes] = useState<Snooze[]>([])
  const [selectedMinutes, setSelectedMinutes] = useState(30)
  const [custom, setCustom] = useState('')
  const [deviceCustom, setDeviceCustom] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [now, setNow] = useState(Date.now())

  const load = useCallback(
    async (signal?: AbortSignal) => {
      try {
        setSnoozes(await fetchSnoozes(signal))
      } catch (err: unknown) {
        if (signal?.aborted) return
        if (isSessionExpired(err)) onSessionExpired()
      }
    },
    [onSessionExpired],
  )

  useEffect(() => {
    const controller = new AbortController()
    load(controller.signal)
    // PWA can stay mounted overnight: refetch on return so an expired mute
    // never still looks active (and a mute set elsewhere shows up).
    const onVisible = () => { if (!document.hidden) load() }
    window.addEventListener('focus', onVisible)
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      controller.abort()
      window.removeEventListener('focus', onVisible)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [load])

  // Tick the countdown once a minute; drop expired snoozes locally (the
  // server auto-resumes at expiry, this only keeps the label honest).
  useEffect(() => {
    const id = setInterval(() => {
      setNow(Date.now())
      setSnoozes((rows) => rows.filter((r) => new Date(r.endsAt).getTime() > Date.now()))
    }, 30000)
    return () => clearInterval(id)
  }, [])

  async function act(fn: () => Promise<Snooze[]>) {
    setBusy(true)
    setError(null)
    try {
      setSnoozes(await fn())
      setNow(Date.now())
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setError(err instanceof Error ? err.message : 'Snooze failed.')
    } finally {
      setBusy(false)
    }
  }

  function customMinutes(value: string): number | null {
    const n = Number(value)
    return Number.isInteger(n) && n >= 1 && n <= 1440 ? n : null
  }

  const all = snoozes.find((s) => s.deviceId === null) ?? null
  const activeDevices = devices.filter((d) => !isRemoved(d))

  if (variant === 'home') {
    return (
      <section className="wd-silence" aria-label="Silence alerts">
        <button
          type="button"
          className="wd-silence-main"
          disabled={busy}
          aria-pressed={all != null}
          onClick={() =>
            all ? act(() => cancelSnooze(null)) : act(() => startSnooze(null, selectedMinutes))
          }
        >
          <span className="wd-silence-icon">
            <Icon name="moon" size={22} />
          </span>
          {all ? 'Resume alerts' : 'Silence alerts'}
        </button>
        <div className="wd-silence-presets" role="group" aria-label="Silence duration">
          {PRESETS.map((p) => (
            <button
              key={p.minutes}
              type="button"
              className={
                selectedMinutes === p.minutes
                  ? 'wd-silence-chip is-selected'
                  : 'wd-silence-chip'
              }
              aria-pressed={selectedMinutes === p.minutes}
              disabled={busy}
              onClick={() => {
                setSelectedMinutes(p.minutes)
                // While silenced, tapping a preset changes the window.
                if (all) act(() => startSnooze(null, p.minutes))
              }}
            >
              {p.label}
            </button>
          ))}
        </div>
        {all ? (
          <p className="wd-state-sub wd-silence-status" role="status">
            All devices silenced until {new Date(all.endsAt).toLocaleTimeString()} (
            {remainingLabel(all.endsAt, now)}). Events still record.
          </p>
        ) : null}
        {error ? (
          <p className="wd-state wd-state-error" role="alert">
            {error}
          </p>
        ) : null}
      </section>
    )
  }

  return (
    <section className="wd-card wd-snooze" aria-label="Snooze alerts">
      <div className="wd-card-head">
        <h2>Snooze alerts</h2>
        {all ? (
          <StatusPill tone="warn" dot>
            All silenced · {remainingLabel(all.endsAt, now)}
          </StatusPill>
        ) : (
          <StatusPill tone="ok" dot>
            Alerts on
          </StatusPill>
        )}
      </div>
      <p className="wd-state-sub">
        Pause phone and email delivery. Events still record in Alerts and the
        Incident Vault.
      </p>

      <div className="wd-snooze-row">
        <span className="wd-snooze-scope">All devices</span>
        {PRESETS.map((p) => (
          <button
            key={p.minutes}
            type="button"
            className="wd-btn wd-btn-secondary"
            disabled={busy}
            onClick={() => act(() => startSnooze(null, p.minutes))}
          >
            {p.label}
          </button>
        ))}
        <label className="wd-snooze-custom">
          <span className="wd-sr-only">Custom minutes for all devices</span>
          <input
            inputMode="numeric"
            placeholder="Minutes"
            value={custom}
            onChange={(e) => setCustom(e.target.value.replace(/[^0-9]/g, ''))}
          />
        </label>
        <button
          type="button"
          className="wd-btn wd-btn-secondary"
          disabled={busy || customMinutes(custom) === null}
          onClick={() => {
            const mins = customMinutes(custom)
            if (mins) act(() => startSnooze(null, mins))
          }}
        >
          Snooze
        </button>
        {all ? (
          <button
            type="button"
            className="wd-btn wd-btn-primary"
            disabled={busy}
            onClick={() => act(() => cancelSnooze(null))}
          >
            Resume now
          </button>
        ) : null}
      </div>
      {all ? (
        <p className="wd-state-sub" role="status">
          All devices silenced until {new Date(all.endsAt).toLocaleTimeString()} (
          {remainingLabel(all.endsAt, now)}).
        </p>
      ) : null}

      {activeDevices.length > 0 ? (
        <ul className="wd-snooze-devices">
          {activeDevices.map((device) => {
            const row = snoozes.find((s) => s.deviceId === device.id) ?? null
            const value = deviceCustom[device.id] ?? ''
            return (
              <li key={device.id} className="wd-snooze-row">
                <span className="wd-snooze-scope">{device.name}</span>
                {row ? (
                  <StatusPill tone="warn" dot>
                    {remainingLabel(row.endsAt, now)}
                  </StatusPill>
                ) : null}
                {PRESETS.map((p) => (
                  <button
                    key={p.minutes}
                    type="button"
                    className="wd-btn wd-btn-ghost"
                    disabled={busy}
                    aria-label={`Snooze ${device.name} for ${p.label}`}
                    onClick={() => act(() => startSnooze(device.id, p.minutes))}
                  >
                    {p.label}
                  </button>
                ))}
                <label className="wd-snooze-custom">
                  <span className="wd-sr-only">Custom minutes for {device.name}</span>
                  <input
                    inputMode="numeric"
                    placeholder="Minutes"
                    value={value}
                    onChange={(e) =>
                      setDeviceCustom((prev) => ({
                        ...prev,
                        [device.id]: e.target.value.replace(/[^0-9]/g, ''),
                      }))
                    }
                  />
                </label>
                <button
                  type="button"
                  className="wd-btn wd-btn-ghost"
                  disabled={busy || customMinutes(value) === null}
                  aria-label={`Snooze ${device.name} custom`}
                  onClick={() => {
                    const mins = customMinutes(value)
                    if (mins) act(() => startSnooze(device.id, mins))
                  }}
                >
                  Snooze
                </button>
                {row ? (
                  <button
                    type="button"
                    className="wd-btn wd-btn-secondary"
                    disabled={busy}
                    aria-label={`Resume ${device.name}`}
                    onClick={() => act(() => cancelSnooze(device.id))}
                  >
                    Resume
                  </button>
                ) : null}
              </li>
            )
          })}
        </ul>
      ) : null}
      {error ? (
        <p className="wd-state wd-state-error" role="alert">
          {error}
        </p>
      ) : null}
    </section>
  )
}

export default SnoozeBar

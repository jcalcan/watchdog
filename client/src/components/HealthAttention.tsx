import { useEffect, useState } from 'react'
import { fetchHealthAttention, isSessionExpired, type HealthAttention as Row } from '../api/watchdog'
import StatusPill from './StatusPill'

/** Devices needing attention, regardless of quiet hours or notification toggles. */
export function HealthAttention({ onSessionExpired }: { onSessionExpired: () => void }) {
  const [rows, setRows] = useState<Row[] | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    fetchHealthAttention(controller.signal)
      .then((r) => { if (!controller.signal.aborted) setRows(r) })
      .catch((err: unknown) => {
        if (controller.signal.aborted) return
        if (isSessionExpired(err)) onSessionExpired()
        else setRows([])
      })
    return () => controller.abort()
  }, [onSessionExpired])

  if (rows == null || rows.length === 0) return null
  return (
    <section className="wd-card wd-health-attention" aria-label="Health attention">
      <div className="wd-card-head"><h2>Needs attention</h2></div>
      <ul className="wd-attention-list">
        {rows.map((r) => (
          <li key={`${r.deviceId}-${r.reason}`} className="wd-attention-row">
            <strong>{r.deviceName}</strong>
            <StatusPill tone="warn">{r.reason}</StatusPill>
            <span className="wd-state-sub">
              since {new Date(r.since).toLocaleString()} · last sample{' '}
              {new Date(r.lastSampleAt).toLocaleString()}
            </span>
          </li>
        ))}
      </ul>
    </section>
  )
}

export default HealthAttention

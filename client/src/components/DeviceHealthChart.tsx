import { useEffect, useMemo, useState } from 'react'
import {
  CartesianGrid,
  Legend,
  Line,
  LineChart,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts'
import {
  fetchDeviceHistory,
  isSessionExpired,
  PowerType,
  type DeviceHistory,
  type PowerType as PowerTypeValue,
} from '../api/watchdog'

interface DeviceHealthChartProps {
  deviceId: string
  deviceName: string
  powerType?: PowerTypeValue
  /** Called when a data call returns 401 so the app can route to sign-in. */
  onSessionExpired: () => void
}

interface ChartPoint {
  /** Epoch millis of the sample, used for the time axis. */
  t: number
  batteryPercent: number | null
  /** Online state projected onto 0..100 so it shares the battery axis. */
  onlineValue: number | null
}

/**
 * Known Ring signal-strength categories mapped to an ordinal rank with an
 * explicit, labeled scale. Signal is a QUALITATIVE string, so it is never
 * plotted as a raw numeric line; any value not in this map is shown as text in
 * the signal list (below), never silently coerced to a number.
 */
const SIGNAL_RANK: Record<string, number> = {
  poor: 1,
  fair: 2,
  good: 3,
  excellent: 4,
}

const SIGNAL_LABEL: Record<number, string> = {
  1: 'poor',
  2: 'fair',
  3: 'good',
  4: 'excellent',
}

interface SignalRow {
  sampledAt: string
  /** The raw categorical value as reported by Ring (e.g. "good"). */
  value: string
  /** Mapped ordinal rank, or null when the value is not a known category. */
  rank: number | null
}

/**
 * Merge the battery + online series into one set of chart points keyed by
 * timestamp. Signal is handled separately (categorical) and is not merged here.
 */
function toChartPoints(history: DeviceHistory): ChartPoint[] {
  const byTime = new Map<number, ChartPoint>()

  function pointAt(sampledAt: string): ChartPoint {
    const t = new Date(sampledAt).getTime()
    let point = byTime.get(t)
    if (!point) {
      point = { t, batteryPercent: null, onlineValue: null }
      byTime.set(t, point)
    }
    return point
  }

  for (const b of history.battery) {
    // Backend already excludes null battery readings from this series.
    pointAt(b.sampledAt).batteryPercent = b.batteryPercent
  }
  for (const o of history.online) {
    pointAt(o.sampledAt).onlineValue = o.online ? 100 : 0
  }

  return [...byTime.values()].sort((a, b) => a.t - b.t)
}

/** True when the device reported at least one real battery reading. */
function hasBattery(history: DeviceHistory): boolean {
  return history.battery.length > 0
}

/** Build signal rows newest first, with honest category -> rank mapping. */
function toSignalRows(history: DeviceHistory): SignalRow[] {
  return history.signal
    .map((s) => ({
      sampledAt: s.sampledAt,
      value: s.value,
      rank: s.value in SIGNAL_RANK ? SIGNAL_RANK[s.value] : null,
    }))
    .sort((a, b) => new Date(b.sampledAt).getTime() - new Date(a.sampledAt).getTime())
}

/**
 * R3 — Health Guardian time-series chart. Loads /api/devices/{id}/history for
 * the selected device and plots battery %, online/offline, and signal history
 * with recharts. The online line is scaled to 0 (offline) / 100 (online). A
 * 401 routes the app back to sign-in via onSessionExpired; loading, empty and
 * error states are all surfaced.
 */
export function DeviceHealthChart({
  deviceId,
  deviceName,
  powerType,
  onSessionExpired,
}: DeviceHealthChartProps) {
  const [history, setHistory] = useState<DeviceHistory | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    setError(null)
    fetchDeviceHistory(deviceId, undefined, controller.signal)
      .then((loaded) => {
        setHistory(loaded)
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
        setError(
          err instanceof Error ? err.message : 'Failed to load health history.',
        )
        setLoading(false)
      })
    return () => controller.abort()
  }, [deviceId, onSessionExpired])

  const points = useMemo(
    () => (history ? toChartPoints(history) : []),
    [history],
  )
  const showBattery = useMemo(() => (history ? hasBattery(history) : false), [history])
  const signalRows = useMemo(
    () => (history ? toSignalRows(history) : []),
    [history],
  )

  if (loading) {
    return <p className="wd-status">Loading health history…</p>
  }
  if (error) {
    return (
      <p className="wd-status wd-error">Could not load health history: {error}</p>
    )
  }
  if (points.length === 0 && signalRows.length === 0) {
    return (
      <p className="wd-status">No health samples recorded yet for {deviceName}.</p>
    )
  }

  return (
    <div className="wd-chart">
      <h3>Health history: {deviceName}</h3>

      <ResponsiveContainer width="100%" height={320}>
        <LineChart data={points} margin={{ top: 16, right: 24, bottom: 16, left: 0 }}>
          <CartesianGrid strokeDasharray="3 3" />
          <XAxis
            dataKey="t"
            type="number"
            domain={['dataMin', 'dataMax']}
            scale="time"
            tickFormatter={(value: number) => new Date(value).toLocaleDateString()}
          />
          <YAxis domain={[0, 100]} tickFormatter={(value: number) => `${value}`} />
          <Tooltip
            labelFormatter={(value) => new Date(value as number).toLocaleString()}
            formatter={(value, name) => {
              if (name === 'Online') {
                return [value === 100 ? 'online' : 'offline', 'Status']
              }
              return [value == null ? 'n/a' : `${value}%`, 'Battery %']
            }}
          />
          <Legend />
          {/* Battery line ONLY when the device actually reports battery; a
              line-powered device has no battery series and shows none. */}
          {showBattery ? (
            <Line
              type="monotone"
              name="Battery %"
              dataKey="batteryPercent"
              stroke="#2563eb"
              connectNulls
              dot={false}
            />
          ) : null}
          <Line
            type="stepAfter"
            name="Online"
            dataKey="onlineValue"
            stroke="#16a34a"
            connectNulls
            dot={false}
          />
        </LineChart>
      </ResponsiveContainer>

      {!showBattery ? (
        <p className="wd-status wd-chart-note">
          {powerType === PowerType.LinePowered
            ? 'This device is line-powered and reports no battery level.'
            : 'Ring does not report battery level for cameras and doorbells. Watchdog tracks online status and last check-in for this device.'}
        </p>
      ) : null}

      {/* Signal strength is a QUALITATIVE value (e.g. "good"); it is shown as a
          labeled categorical series, never as a numeric line. */}
      {signalRows.length > 0 ? (
        <div className="wd-signal-series" aria-label="Signal strength history">
          <h4>Signal strength</h4>
          <ul className="wd-signal-list">
            {signalRows.map((s) => (
              <li key={`${s.sampledAt}-${s.value}`} className="wd-signal-row">
                <span className="wd-signal-time">
                  {new Date(s.sampledAt).toLocaleString()}
                </span>
                <span className="wd-signal-value">
                  {s.rank != null ? SIGNAL_LABEL[s.rank] : s.value}
                </span>
              </li>
            ))}
          </ul>
        </div>
      ) : null}
    </div>
  )
}

export default DeviceHealthChart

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
  type DeviceHistory,
} from '../api/watchdog'

interface DeviceHealthChartProps {
  deviceId: string
  deviceName: string
  /** Called when a data call returns 401 so the app can route to sign-in. */
  onSessionExpired: () => void
}

interface ChartPoint {
  /** Epoch millis of the sample, used for the time axis. */
  t: number
  batteryPercent: number | null
  /** Online state projected onto 0..100 so it shares the battery axis. */
  onlineValue: number | null
  /** Signal strength value as reported by the backend. */
  signal: number | null
}

/**
 * Merge the three independent series (battery, online, signal) into one set of
 * chart points keyed by timestamp. Each series contributes only its own field;
 * missing fields stay null so recharts can connectNulls across gaps.
 */
function toChartPoints(history: DeviceHistory): ChartPoint[] {
  const byTime = new Map<number, ChartPoint>()

  function pointAt(sampledAt: string): ChartPoint {
    const t = new Date(sampledAt).getTime()
    let point = byTime.get(t)
    if (!point) {
      point = { t, batteryPercent: null, onlineValue: null, signal: null }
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
  for (const s of history.signal) {
    pointAt(s.sampledAt).signal = s.value
  }

  return [...byTime.values()].sort((a, b) => a.t - b.t)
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

  if (loading) {
    return <p className="wd-status">Loading health history…</p>
  }
  if (error) {
    return (
      <p className="wd-status wd-error">Could not load health history: {error}</p>
    )
  }
  if (points.length === 0) {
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
          <YAxis tickFormatter={(value: number) => `${value}`} />
          <Tooltip
            labelFormatter={(value) => new Date(value as number).toLocaleString()}
            formatter={(value, name) => {
              if (name === 'Online') {
                return [value === 100 ? 'online' : 'offline', 'Status']
              }
              if (name === 'Signal') {
                return [value == null ? 'n/a' : `${value}`, 'Signal']
              }
              return [value == null ? 'n/a' : `${value}%`, 'Battery']
            }}
          />
          <Legend />
          <Line
            type="monotone"
            name="Battery %"
            dataKey="batteryPercent"
            stroke="#2563eb"
            connectNulls
            dot={false}
          />
          <Line
            type="stepAfter"
            name="Online"
            dataKey="onlineValue"
            stroke="#16a34a"
            connectNulls
            dot={false}
          />
          <Line
            type="monotone"
            name="Signal"
            dataKey="signal"
            stroke="#d97706"
            connectNulls
            dot={false}
          />
        </LineChart>
      </ResponsiveContainer>
    </div>
  )
}

export default DeviceHealthChart

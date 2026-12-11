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
import { fetchDeviceHealth, type HealthSample } from '../api/watchdog'

interface DeviceHealthChartProps {
  deviceId: string
  deviceName: string
}

interface ChartPoint {
  /** Epoch millis of the sample, used for the time axis. */
  t: number
  label: string
  batteryPercent: number | null
  /** Online state projected onto 0..100 so it shares the battery axis. */
  onlineValue: number
}

function toChartPoints(samples: HealthSample[]): ChartPoint[] {
  return samples.map((sample) => {
    const date = new Date(sample.sampledAt)
    return {
      t: date.getTime(),
      label: date.toLocaleString(),
      batteryPercent: sample.batteryPercent,
      onlineValue: sample.onlineState ? 100 : 0,
    }
  })
}

/**
 * Health Guardian time-series chart. Loads /api/devices/{id}/health for the
 * selected device and plots battery % and online/offline over sampled_at from
 * the STORED samples the API returns (the Week-1 charting exit behavior). The
 * online line is scaled to 0 (offline) / 100 (online) so it shares the 0..100
 * axis with battery.
 */
export function DeviceHealthChart({ deviceId, deviceName }: DeviceHealthChartProps) {
  const [samples, setSamples] = useState<HealthSample[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    setError(null)
    fetchDeviceHealth(deviceId, controller.signal)
      .then((loaded) => {
        setSamples(loaded)
        setLoading(false)
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) {
          return
        }
        setError(err instanceof Error ? err.message : 'Failed to load health samples.')
        setLoading(false)
      })
    return () => controller.abort()
  }, [deviceId])

  const points = useMemo(() => toChartPoints(samples), [samples])

  if (loading) {
    return <p className="wd-status">Loading health history…</p>
  }
  if (error) {
    return <p className="wd-status wd-error">Could not load health history: {error}</p>
  }
  if (points.length === 0) {
    return <p className="wd-status">No health samples recorded yet for {deviceName}.</p>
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
            dot={false}
          />
        </LineChart>
      </ResponsiveContainer>
    </div>
  )
}

export default DeviceHealthChart

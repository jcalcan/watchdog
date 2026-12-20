import type { ReactNode } from 'react'

interface StatCardProps {
  label: string
  /** The real value to show. Pass "—" only when data is genuinely unavailable. */
  value: ReactNode
  /** Optional secondary line (e.g. a pill or small caption). */
  hint?: ReactNode
}

/**
 * A summary stat card for the dashboard header row. Values come from real API
 * data only — never invented metrics. When a stat cannot be computed the caller
 * omits the card rather than showing a fake number.
 */
export function StatCard({ label, value, hint }: StatCardProps) {
  return (
    <div className="wd-stat-card">
      <span className="wd-stat-label">{label}</span>
      <span className="wd-stat-value">{value}</span>
      {hint ? <span className="wd-stat-hint">{hint}</span> : null}
    </div>
  )
}

export default StatCard

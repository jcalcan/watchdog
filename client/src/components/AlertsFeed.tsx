import { useCallback, useEffect, useMemo, useState } from 'react'
import {
  fetchAlerts,
  groupAlerts,
  isSessionExpired,
  type Alert,
} from '../api/watchdog'

interface AlertsFeedProps {
  /** Called when a data call returns 401 so the app can route to sign-in. */
  onSessionExpired: () => void
}

/** Human label for a Ring event type (keeps unknown types readable). */
function eventLabel(eventType: string): string {
  switch (eventType) {
    case 'motion_detected':
      return 'Motion'
    case 'button_press':
      return 'Doorbell press'
    case 'contact_sensor_faulted':
      return 'Contact opened'
    case 'contact_sensor_cleared':
      return 'Contact closed'
    default:
      // Fall back to a readable form of the raw type (never hide unknowns).
      return eventType.replace(/_/g, ' ')
  }
}

/** "Motion · human" when a sub_type is present, else just the event label. */
function alertLabel(alert: Alert): string {
  const base = eventLabel(alert.eventType)
  return alert.subType ? `${base} · ${alert.subType}` : base
}

/**
 * Verified Alerts feed. Loads /api/alerts (newest first), groups the flat list
 * into incident cards by groupId, and shows device names, event labels, local
 * time, and a count when a group has more than one alert. Loading, empty, and
 * error states plus a Refresh button. A 401 routes back to sign-in.
 */
export function AlertsFeed({ onSessionExpired }: AlertsFeedProps) {
  const [alerts, setAlerts] = useState<Alert[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [refreshing, setRefreshing] = useState(false)

  const load = useCallback(
    async (signal?: AbortSignal) => {
      setError(null)
      try {
        const page = await fetchAlerts(undefined, signal)
        if (signal?.aborted) return
        setAlerts(page.alerts)
      } catch (err: unknown) {
        if (signal?.aborted) return
        if (isSessionExpired(err)) {
          onSessionExpired()
          return
        }
        setError(err instanceof Error ? err.message : 'Failed to load alerts.')
      }
    },
    [onSessionExpired],
  )

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    load(controller.signal).finally(() => {
      if (!controller.signal.aborted) setLoading(false)
    })
    return () => controller.abort()
  }, [load])

  async function handleRefresh() {
    setRefreshing(true)
    await load()
    setRefreshing(false)
  }

  const groups = useMemo(() => groupAlerts(alerts), [alerts])

  return (
    <section className="wd-panel wd-panel-alerts" aria-label="Alerts">
      <div className="wd-alerts-header">
        <h2>Alerts</h2>
        <button
          type="button"
          className="wd-refresh-alerts"
          onClick={handleRefresh}
          disabled={refreshing || loading}
          aria-busy={refreshing}
        >
          {refreshing ? 'Refreshing…' : 'Refresh'}
        </button>
      </div>

      {loading ? (
        <p className="wd-status">Loading alerts…</p>
      ) : error ? (
        <p className="wd-status wd-error" role="alert">
          Could not load alerts: {error}
        </p>
      ) : groups.length === 0 ? (
        <p className="wd-status">No alerts yet.</p>
      ) : (
        <ul className="wd-alert-groups">
          {groups.map((group) => (
            <li key={group.groupId} className="wd-alert-card">
              <div className="wd-alert-card-header">
                <span className="wd-alert-time">
                  {new Date(group.latestAt).toLocaleString()}
                </span>
                {group.alerts.length > 1 ? (
                  <span className="wd-alert-count" aria-label="events in this incident">
                    {group.alerts.length} events
                  </span>
                ) : null}
              </div>
              <ul className="wd-alert-items">
                {group.alerts.map((alert) => (
                  <li key={alert.id} className="wd-alert-item">
                    <span className="wd-alert-device">{alert.deviceName}</span>
                    <span className="wd-alert-event">{alertLabel(alert)}</span>
                    <span className="wd-alert-item-time">
                      {new Date(alert.createdAt).toLocaleTimeString()}
                    </span>
                  </li>
                ))}
              </ul>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

export default AlertsFeed

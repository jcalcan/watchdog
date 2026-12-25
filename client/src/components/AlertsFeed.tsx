import { useCallback, useEffect, useMemo, useState } from 'react'
import {
  fetchAlerts,
  groupAlerts,
  isSessionExpired,
  type Alert,
} from '../api/watchdog'
import IncidentCard from './IncidentCard'

/** Initial page size — a sensible cap so there is no wall of rows. */
const PAGE_SIZE = 10

interface AlertsFeedProps {
  /** Called when a data call returns 401 so the app can route to sign-in. */
  onSessionExpired: () => void
  /** Lifts the loaded alerts so the parent can derive summary stats (real data). */
  onAlertsChange?: (alerts: Alert[]) => void
  /** Opens an incident directly in the Vault (snapshot, clip, timeline). */
  onOpenIncident: (groupId: string) => void
}

/**
 * Verified Alerts feed. Loads the first page of /api/alerts (newest first,
 * capped at PAGE_SIZE) and renders grouped incident cards. A "Load more" button
 * pages via the existing cursor, so the initial view is never a 49-row wall.
 * Loading, empty, and error states plus a Refresh button. A 401 routes to sign-in.
 */
export function AlertsFeed({ onSessionExpired, onAlertsChange, onOpenIncident }: AlertsFeedProps) {
  const [alerts, setAlerts] = useState<Alert[]>([])
  const [cursor, setCursor] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [refreshing, setRefreshing] = useState(false)
  const [loadingMore, setLoadingMore] = useState(false)

  const publish = useCallback(
    (next: Alert[]) => {
      setAlerts(next)
      onAlertsChange?.(next)
    },
    [onAlertsChange],
  )

  const loadFirst = useCallback(
    async (signal?: AbortSignal) => {
      setError(null)
      try {
        const page = await fetchAlerts({ limit: PAGE_SIZE }, signal)
        if (signal?.aborted) return
        publish(page.alerts)
        setCursor(page.nextCursor)
      } catch (err: unknown) {
        if (signal?.aborted) return
        if (isSessionExpired(err)) {
          onSessionExpired()
          return
        }
        setError(err instanceof Error ? err.message : 'Failed to load alerts.')
      }
    },
    [onSessionExpired, publish],
  )

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    loadFirst(controller.signal).finally(() => {
      if (!controller.signal.aborted) setLoading(false)
    })
    return () => controller.abort()
  }, [loadFirst])

  async function handleRefresh() {
    setRefreshing(true)
    await loadFirst()
    setRefreshing(false)
  }

  async function handleLoadMore() {
    if (!cursor) return
    setLoadingMore(true)
    try {
      const page = await fetchAlerts({ limit: PAGE_SIZE, cursor })
      publish([...alerts, ...page.alerts])
      setCursor(page.nextCursor)
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setError(err instanceof Error ? err.message : 'Failed to load more alerts.')
    } finally {
      setLoadingMore(false)
    }
  }

  const groups = useMemo(() => groupAlerts(alerts), [alerts])

  return (
    <section className="wd-card wd-alerts" aria-label="Alerts">
      <div className="wd-card-head">
        <h2>Alerts</h2>
        <button
          type="button"
          className="wd-btn wd-btn-secondary"
          onClick={handleRefresh}
          disabled={refreshing || loading}
          aria-busy={refreshing}
        >
          {refreshing ? 'Refreshing…' : 'Refresh'}
        </button>
      </div>

      {loading ? (
        <p className="wd-state wd-state-loading">Loading alerts…</p>
      ) : error ? (
        <p className="wd-state wd-state-error" role="alert">
          Could not load alerts: {error}
        </p>
      ) : groups.length === 0 ? (
        <div className="wd-state wd-state-empty">
          <p className="wd-state-title">No alerts yet</p>
          <p className="wd-state-sub">Verified alerts from your Ring devices will appear here.</p>
        </div>
      ) : (
        <>
          <ul className="wd-incidents">
            {groups.map((group) => (
              <IncidentCard key={group.groupId} group={group} onOpen={onOpenIncident} />
            ))}
          </ul>
          {cursor ? (
            <div className="wd-alerts-more">
              <button
                type="button"
                className="wd-btn wd-btn-secondary"
                onClick={handleLoadMore}
                disabled={loadingMore}
                aria-busy={loadingMore}
              >
                {loadingMore ? 'Loading…' : 'Load more'}
              </button>
            </div>
          ) : null}
        </>
      )}
    </section>
  )
}

export default AlertsFeed

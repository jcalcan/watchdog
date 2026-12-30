import { useCallback, useEffect, useState } from 'react'
import {
  downloadIncidentExport,
  fetchIncidentDetail,
  fetchIncidentMedia,
  incidentMediaUrl,
  fetchIncidents,
  humanizeTimelineDetail,
  incidentSummaryText,
  isRemoved,
  mediaUnavailableLabel,
  suppressedReasonLabel,
  isSessionExpired,
  type Device,
  type IncidentDetail,
  type IncidentSummary,
} from '../api/watchdog'
import { eventLabel } from './IncidentCard'
import StatusPill from './StatusPill'

const EVENT_TYPES = [
  'motion_detected',
  'button_press',
  'contact_sensor_faulted',
  'contact_sensor_cleared',
]

interface IncidentVaultProps {
  devices: Device[]
  onSessionExpired: () => void
  /** Incident to open on arrival (e.g. Home "View report"). */
  initialGroupId?: string | null
}

function deliveryPill(row: IncidentSummary) {
  if (!row.notificationStatus) return null
  if (row.notificationStatus === 'suppressed') {
    return (
      <StatusPill tone="warn">
        Suppressed{row.suppressedReason ? ` · ${suppressedReasonLabel(row.suppressedReason)}` : ''}
      </StatusPill>
    )
  }
  if (row.notificationStatus === 'sent') return <StatusPill tone="ok">Notified</StatusPill>
  if (row.notificationStatus === 'failed') return <StatusPill tone="danger">Delivery failed</StatusPill>
  return (
    <StatusPill tone="neutral">
      {row.notificationStatus.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase())}
    </StatusPill>
  )
}

/**
 * Incident Vault: searchable/filterable incident history with timeline,
 * authenticated snapshot/clip media, copyable summary, and JSON/CSV/ZIP
 * report download. Sensor-only incidents stay timeline-only.
 */
export function IncidentVault({ devices, onSessionExpired, initialGroupId }: IncidentVaultProps) {
  const [rows, setRows] = useState<IncidentSummary[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [search, setSearch] = useState('')
  const [deviceId, setDeviceId] = useState('')
  const [eventType, setEventType] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [detail, setDetail] = useState<IncidentDetail | null>(null)
  const [detailLoading, setDetailLoading] = useState<string | null>(null)
  const [copied, setCopied] = useState(false)
  const [mediaFetching, setMediaFetching] = useState(false)

  const load = useCallback(
    async (signal?: AbortSignal) => {
      setError(null)
      try {
        setRows(
          await fetchIncidents(
            {
              q: search.trim() || undefined,
              deviceId: deviceId || undefined,
              eventType: eventType || undefined,
              from: from ? new Date(`${from}T00:00:00`).toISOString() : undefined,
              to: to ? new Date(`${to}T23:59:59`).toISOString() : undefined,
              limit: 50,
            },
            signal,
          ),
        )
      } catch (err: unknown) {
        if (signal?.aborted) return
        if (isSessionExpired(err)) {
          onSessionExpired()
          return
        }
        setError(err instanceof Error ? err.message : 'Failed to load incidents.')
      }
    },
    [search, deviceId, eventType, from, to, onSessionExpired],
  )

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    load(controller.signal).finally(() => {
      if (!controller.signal.aborted) setLoading(false)
    })
    return () => controller.abort()
  }, [load])

  async function openDetail(groupId: string) {
    if (detail?.groupId === groupId) {
      setDetail(null)
      return
    }
    setDetailLoading(groupId)
    setCopied(false)
    try {
      setDetail(await fetchIncidentDetail(groupId))
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setError(err instanceof Error ? err.message : 'Failed to load incident.')
    } finally {
      setDetailLoading(null)
    }
  }

  // Arriving from Home "View report": open that incident's detail once.
  useEffect(() => {
    if (!initialGroupId) return
    let cancelled = false
    setDetailLoading(initialGroupId)
    fetchIncidentDetail(initialGroupId)
      .then((d) => {
        if (!cancelled) setDetail(d)
      })
      .catch((err: unknown) => {
        if (cancelled) return
        if (isSessionExpired(err)) onSessionExpired()
        else setError(err instanceof Error ? err.message : 'Failed to load incident.')
      })
      .finally(() => {
        if (!cancelled) setDetailLoading(null)
      })
    return () => {
      cancelled = true
    }
  }, [initialGroupId, onSessionExpired])

  async function requestMedia() {
    if (!detail) return
    setMediaFetching(true)
    try {
      setDetail(await fetchIncidentMedia(detail.groupId))
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setError(err instanceof Error ? err.message : 'Failed to fetch media.')
    } finally {
      setMediaFetching(false)
    }
  }

  async function copySummary() {
    if (!detail) return
    try {
      await navigator.clipboard.writeText(incidentSummaryText(detail))
      setCopied(true)
    } catch {
      setError('Copy failed. Download the JSON or CSV instead.')
    }
  }

  const activeDevices = devices.filter((d) => !isRemoved(d))

  // Arriving from Alerts/Home: show the opened incident at the top, snapshot
  // and clip first, instead of making the user hunt for its row in the list.
  const focusedDetail =
    detail && initialGroupId && detail.groupId === initialGroupId ? detail : null
  const detailPanel = detail ? (
    <div className="wd-vault-detail">
      <p className="wd-state-sub">{detail.mediaNote}</p>
      {detail.media?.length ? (
        <div className="wd-vault-media">
          {detail.media.map((item) => (
            <figure key={item.id} className="wd-vault-media-item">
              {item.status === 'ready' && item.kind === 'snapshot' ? (
                <img
                  src={incidentMediaUrl(detail.groupId, item.id)}
                  alt={`${item.deviceName} snapshot`}
                  loading="lazy"
                />
              ) : item.status === 'ready' && item.kind === 'clip' ? (
                <video
                  src={incidentMediaUrl(detail.groupId, item.id)}
                  controls
                  preload="metadata"
                  aria-label={`${item.deviceName} clip`}
                />
              ) : (
                <div className="wd-vault-media-placeholder">
                  {item.status === 'pending'
                    ? 'Media pending'
                    : 'Media unavailable'}
                </div>
              )}
              <figcaption>
                <strong>{item.deviceName} · {item.kind}</strong>
                <span>
                  {item.status}
                  {item.unavailableReason ? ` · ${mediaUnavailableLabel(item.unavailableReason)}` : ''}
                  {item.sizeBytes != null
                    ? ` · ${(item.sizeBytes / 1024 / 1024).toFixed(1)} MB`
                    : ''}
                </span>
                {item.status === 'ready' ? (
                  <a
                    href={incidentMediaUrl(detail.groupId, item.id, true)}
                    download={item.fileName ?? undefined}
                  >
                    Download {item.kind}
                  </a>
                ) : null}
              </figcaption>
            </figure>
          ))}
        </div>
      ) : null}
      <ol className="wd-vault-timeline">
        {detail.timeline.map((t, i) => (
          <li key={i} className="wd-vault-entry">
            <time dateTime={t.at}>
              {new Date(t.at).toLocaleString()}
            </time>
            <span className="wd-vault-entry-title">{t.title}</span>
            {t.detail ? (
              <span className="wd-vault-entry-detail">{humanizeTimelineDetail(t.detail)}</span>
            ) : null}
          </li>
        ))}
      </ol>
      <div className="wd-vault-actions">
        <button type="button" className="wd-btn wd-btn-secondary" onClick={copySummary}>
          {copied ? 'Copied' : 'Copy summary'}
        </button>
        <button
          type="button"
          className="wd-btn wd-btn-secondary"
          onClick={() => downloadIncidentExport(detail.groupId, 'json')}
        >
          Download JSON
        </button>
        <button
          type="button"
          className="wd-btn wd-btn-secondary"
          onClick={() => downloadIncidentExport(detail.groupId, 'csv')}
        >
          Download CSV
        </button>
        <button
          type="button"
          className="wd-btn wd-btn-secondary"
          onClick={() => downloadIncidentExport(detail.groupId, 'zip')}
        >
          Download report ZIP
        </button>
        {!detail.mediaNote.startsWith('Sensor-only') ? (
          <button
            type="button"
            className="wd-btn wd-btn-secondary"
            onClick={requestMedia}
            disabled={mediaFetching}
          >
            {mediaFetching ? 'Fetching…' : 'Fetch media'}
          </button>
        ) : null}
      </div>
    </div>
  ) : null

  return (
    <section className="wd-card wd-vault" aria-label="Incident Vault">
      <div className="wd-card-head">
        <h2>Incident Vault</h2>
        <button
          type="button"
          className="wd-btn wd-btn-secondary"
          onClick={() => load()}
          disabled={loading}
        >
          Refresh
        </button>
      </div>

      {focusedDetail ? (
        <div className="wd-vault-focused" aria-label="Opened incident">
          <h3>
            {[...new Set(focusedDetail.alerts.map((a) => a.deviceName))].join(', ') ||
              'Opened incident'}{' '}
            · {new Date(focusedDetail.startedAt).toLocaleString()}
          </h3>
          {detailPanel}
        </div>
      ) : initialGroupId && detailLoading === initialGroupId ? (
        <p className="wd-state wd-state-loading">Opening incident…</p>
      ) : null}

      <div className="wd-vault-filters">
        <label className="wd-field wd-vault-filter-search">
          <span>Search</span>
          <input
            type="search"
            placeholder="Device, event, human…"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
        </label>
        <label className="wd-field">
          <span>Device</span>
          <select value={deviceId} onChange={(e) => setDeviceId(e.target.value)}>
            <option value="">All devices</option>
            {activeDevices.map((d) => (
              <option key={d.id} value={d.id}>
                {d.name}
              </option>
            ))}
          </select>
        </label>
        <label className="wd-field">
          <span>Event</span>
          <select value={eventType} onChange={(e) => setEventType(e.target.value)}>
            <option value="">All events</option>
            {EVENT_TYPES.map((t) => (
              <option key={t} value={t}>
                {eventLabel(t)}
              </option>
            ))}
          </select>
        </label>
        {/* One grouped control: From and To always sit side by side in
            equal halves with the arrow between them, so To can never be
            orphaned on its own row by the filter grid wrapping. A div
            group, not fieldset/legend: legend layout shifted the date
            inputs below the Search/Device/Event row, and fieldset's
            min-content sizing overflowed phone viewports. From/To are
            prefix labels inside the input shells, so the group has the
            same single label row as every other filter and all inputs
            share one baseline row on desktop. */}
        <div className="wd-field wd-vault-date-range" role="group" aria-label="Date range">
          <span aria-hidden="true">Date range</span>
          <div className="wd-date-range-row">
            <label className="wd-date-field">
              <span>From</span>
              <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
            </label>
            <span className="wd-date-range-arrow" aria-hidden="true">
              →
            </span>
            <label className="wd-date-field">
              <span>To</span>
              <input type="date" value={to} onChange={(e) => setTo(e.target.value)} />
            </label>
          </div>
        </div>
      </div>

      {loading ? (
        <p className="wd-state wd-state-loading">Loading incidents…</p>
      ) : error ? (
        <p className="wd-state wd-state-error" role="alert">
          {error}
        </p>
      ) : rows.length === 0 ? (
        <div className="wd-state wd-state-empty">
          <p className="wd-state-title">No incidents match</p>
          <p className="wd-state-sub">Try a wider date range or clear the filters.</p>
        </div>
      ) : (
        <ul className="wd-incidents">
          {rows.map((row) => (
            <li key={row.groupId} className="wd-incident">
              {/* Title/meta own the full card width; the delivery badge and
                  Details sit in their own row below so neither can squeeze
                  the heading into a narrow column on a phone. */}
              <div className="wd-incident-head wd-vault-incident-head">
                <div className="wd-incident-headings">
                  <span className="wd-incident-title">
                    {row.eventCount} event{row.eventCount === 1 ? '' : 's'} ·{' '}
                    {row.deviceNames.join(', ')}
                  </span>
                  <span className="wd-incident-meta">
                    {new Date(row.startedAt).toLocaleString()} ·{' '}
                    {row.eventTypes.map(eventLabel).join(', ')}
                  </span>
                </div>
                <div className="wd-incident-actions">
                  {deliveryPill(row)}
                  <button
                    type="button"
                    className="wd-btn wd-btn-secondary wd-incident-toggle"
                    aria-expanded={detail?.groupId === row.groupId}
                    disabled={detailLoading === row.groupId}
                    onClick={() => openDetail(row.groupId)}
                  >
                    {detailLoading === row.groupId
                      ? 'Loading…'
                      : detail?.groupId === row.groupId
                        ? 'Close'
                        : 'Details'}
                  </button>
                </div>
              </div>

              {detail?.groupId === row.groupId && !focusedDetail ? detailPanel : null}
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

export default IncidentVault

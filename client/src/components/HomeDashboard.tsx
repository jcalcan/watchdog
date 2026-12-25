import { useCallback, useEffect, useRef, useState } from 'react'
import {
  fetchAlerts,
  fetchDevices,
  fetchHealthAttention,
  fetchIncidentDetail,
  fetchIncidents,
  incidentMediaUrl,
  isRemoved,
  isSessionExpired,
  LinkState,
  type Device,
  type HealthAttention as HealthRow,
  type IncidentDetail,
  type IncidentSummary,
  type LinkState as LinkStateType,
} from '../api/watchdog'
import Icon, { type IconName } from './Icons'
import { eventLabel } from './IncidentCard'
import SnoozeBar from './SnoozeBar'

export type DashboardTab = 'home' | 'alerts' | 'devices' | 'vault' | 'settings'

interface HomeDashboardProps {
  linkState: LinkStateType | null
  onNavigate: (tab: DashboardTab) => void
  onViewReport: (groupId: string) => void
  onSessionExpired: () => void
  /** Lifts devices so other tabs (Vault filters, Settings mutes) can use them. */
  onDevicesChange?: (devices: Device[]) => void
}

interface HomeData {
  devices: Device[]
  alertsToday: number
  lastAlertAt: string | null
  health: HealthRow[]
  incidents: IncidentSummary[]
  latestDetail: IncidentDetail | null
}

function isToday(iso: string, now: Date): boolean {
  const d = new Date(iso)
  return (
    d.getFullYear() === now.getFullYear() &&
    d.getMonth() === now.getMonth() &&
    d.getDate() === now.getDate()
  )
}

function timeLabel(iso: string): string {
  const d = new Date(iso)
  const today = isToday(iso, new Date())
  return today
    ? `Today · ${d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}`
    : d.toLocaleString([], {
        month: 'short',
        day: 'numeric',
        hour: 'numeric',
        minute: '2-digit',
      })
}

interface TileProps {
  icon: IconName
  tone: string
  label: string
  detail: string
  badge?: number
  onClick: () => void
}

function Tile({ icon, tone, label, detail, badge, onClick }: TileProps) {
  return (
    <button
      type="button"
      className="wd-tile"
      onClick={onClick}
      aria-label={`${label}: ${detail}`}
    >
      <span className={`wd-tile-icon wd-tile-${tone}`}>
        <Icon name={icon} size={26} />
        {badge != null && badge > 0 ? (
          <span className="wd-tile-badge" aria-hidden="true">
            {badge > 99 ? '99+' : badge}
          </span>
        ) : null}
      </span>
      <span className="wd-tile-label">{label}</span>
      <span className="wd-tile-detail">{detail}</span>
    </button>
  )
}

/**
 * Home tab: one-glance status only. All quiet / needs attention, devices
 * online, last alert, silence control, four icon tiles with real counts, and
 * the latest incident. Full feeds live in their own tabs.
 */
export function HomeDashboard({
  linkState,
  onNavigate,
  onViewReport,
  onSessionExpired,
  onDevicesChange,
}: HomeDashboardProps) {
  const [data, setData] = useState<HomeData | null>(null)
  const [error, setError] = useState<string | null>(null)

  const loadingRef = useRef(false)
  const load = useCallback(async () => {
    if (loadingRef.current) return
    loadingRef.current = true
    const controller = new AbortController()
    const { signal } = controller
    try {
      const [devices, alertPage, health, incidents] = await Promise.all([
        fetchDevices(signal),
        fetchAlerts({ limit: 50 }, signal),
        fetchHealthAttention(signal).catch((err: unknown) => {
          if (isSessionExpired(err)) throw err
          return [] as HealthRow[]
        }),
        fetchIncidents({ limit: 100 }, signal),
      ])
      onDevicesChange?.(devices)
      // Latest = newest activity across ALL household devices, grouped.
      // Sort defensively by endedAt so a group with the newest alert wins
      // even if the API order changes.
      const sorted = [...incidents].sort(
        (a, b) =>
          new Date(b.endedAt).getTime() - new Date(a.endedAt).getTime() ||
          new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime(),
      )
      let latestDetail: IncidentDetail | null = null
      if (sorted.length > 0) {
        latestDetail = await fetchIncidentDetail(sorted[0].groupId, signal).catch(
          (err: unknown) => {
            if (isSessionExpired(err)) throw err
            return null
          },
        )
      }
      const now = new Date()
      setData({
        devices,
        alertsToday: alertPage.alerts.filter((a) => isToday(a.createdAt, now)).length,
        lastAlertAt: alertPage.alerts[0]?.createdAt ?? null,
        health,
        incidents: sorted,
        latestDetail,
      })
      setError(null)
    } catch (err: unknown) {
      if (isSessionExpired(err)) onSessionExpired()
      else setError(err instanceof Error ? err.message : 'Could not load your home summary.')
    } finally {
      loadingRef.current = false
    }
    // onDevicesChange is a stable parent callback.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [onSessionExpired])

  useEffect(() => {
    void load()
    // A push/new alert while Home stays open must update Latest incident:
    // refetch on focus/visibility return and every 30s while visible.
    const onVisible = () => {
      if (document.visibilityState === 'visible') void load()
    }
    const timer = window.setInterval(onVisible, 30000)
    window.addEventListener('focus', onVisible)
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      window.clearInterval(timer)
      window.removeEventListener('focus', onVisible)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [load])

  if (error) {
    return (
      <p className="wd-state wd-state-error" role="alert">
        {error}
      </p>
    )
  }
  if (data == null) {
    return <p className="wd-state wd-state-loading">Loading your home…</p>
  }

  const active = data.devices.filter((d) => !isRemoved(d))
  const online = active.filter((d) => d.lastOnlineState === true).length
  const offline = active.filter((d) => d.lastOnlineState === false).length
  const checking = active.filter((d) => d.lastOnlineState == null).length
  const needsAttention =
    data.health.length > 0 ||
    offline > 0 ||
    linkState === LinkState.NeedsRelink ||
    linkState === LinkState.Unlinked
  const latest = data.incidents[0] ?? null
  // Grouped incidents can span several devices: show every device's
  // snapshot/clip, not just the first footage found.
  const latestMedia = data.latestDetail?.media ?? []
  const readySnapshots = latestMedia.filter((m) => m.kind === 'snapshot' && m.status === 'ready')
  const readyClips = latestMedia.filter((m) => m.kind === 'clip' && m.status === 'ready')
  const pendingMedia = latestMedia.filter((m) => m.status !== 'ready')
  const latestTitle = latest
    ? `${latest.deviceNames.join(', ')} ${latest.eventTypes.map(eventLabel).join(', ').toLowerCase()}`
    : null
  const reportCount =
    data.incidents.length >= 100 ? '100+ reports' : `${data.incidents.length} reports`

  return (
    <div className="wd-home">
      <button
        type="button"
        className="wd-home-status"
        onClick={() => onNavigate('devices')}
        aria-label={`Devices: ${active.length === 0 ? 'No devices yet' : `${online} device${online === 1 ? '' : 's'} online${checking ? `, ${checking} checking` : ''}`}, ${needsAttention ? 'needs attention' : 'all quiet'}. Open Devices.`}
      >
        <span className="wd-home-status-icon">
          <Icon name="home" size={30} />
        </span>
        <span className="wd-home-status-text">
          <strong>
            {active.length === 0
              ? 'No devices yet'
              : `${online} device${online === 1 ? '' : 's'} online${checking ? `, ${checking} checking` : ''}`}
          </strong>
          <span className="wd-home-status-sub">
            <Icon name="clock" size={15} />
            {data.lastAlertAt
              ? `Last alert ${timeLabel(data.lastAlertAt)}`
              : 'No alerts yet'}
          </span>
        </span>
        <span
          className={
            needsAttention ? 'wd-home-pill is-attention' : 'wd-home-pill is-quiet'
          }
          aria-hidden="true"
        >
          <span className="wd-pill-dot" />
          {needsAttention ? 'Needs attention' : 'All quiet'}
        </span>
      </button>

      <SnoozeBar devices={data.devices} onSessionExpired={onSessionExpired} variant="home" />

      <nav className="wd-tiles" aria-label="Sections">
        <Tile
          icon="bell"
          tone="rose"
          label="Alerts"
          detail={
            data.alertsToday === 0
              ? 'None today'
              : `${data.alertsToday} today`
          }
          badge={data.alertsToday}
          onClick={() => onNavigate('alerts')}
        />
        <Tile
          icon="video"
          tone="blue"
          label="Devices"
          detail={
            active.length === 0
              ? 'None linked'
              : checking
                ? `${online} online, ${checking} checking`
                : online === active.length
                  ? `${online} online`
                  : `${online} of ${active.length} online`
          }
          onClick={() => onNavigate('devices')}
        />
        <Tile
          icon="folder"
          tone="teal"
          label="Vault"
          detail={reportCount}
          onClick={() => onNavigate('vault')}
        />
        <Tile
          icon="heart"
          tone="rose"
          label="Health"
          detail={
            data.health.length === 0
              ? 'All good'
              : `${data.health.length} need${data.health.length === 1 ? 's' : ''} attention`
          }
          badge={data.health.length}
          onClick={() => onNavigate('devices')}
        />
      </nav>

      <section className="wd-latest" aria-label="Latest incident">
        <div className="wd-latest-head">
          <h2>Latest incident</h2>
          <button
            type="button"
            className="wd-latest-seeall"
            onClick={() => onNavigate('vault')}
          >
            See all
          </button>
        </div>
        {latest ? (
          <article className="wd-latest-card">
            <div className="wd-latest-body">
              <strong className="wd-latest-title">{latestTitle}</strong>
              <span className="wd-home-status-sub">
                <Icon name="clock" size={15} />
                {timeLabel(latest.startedAt)}
              </span>
              <span className="wd-latest-devices" aria-label="Devices in this incident">
                {latest.deviceNames.map((name) => (
                  <span key={name} className="wd-latest-device-chip">{name}</span>
                ))}
              </span>
            </div>
            {data.latestDetail && (readySnapshots.length > 0 || readyClips.length > 0) ? (
              <div className="wd-latest-media" aria-label="Incident footage by device">
                {readySnapshots.map((m) => (
                  <figure key={m.id} className="wd-latest-media-item">
                    <span className="wd-latest-media-frame">
                      <img
                        className="wd-latest-thumb"
                        src={incidentMediaUrl(data.latestDetail!.groupId, m.id)}
                        alt={`${m.deviceName} snapshot`}
                        loading="lazy"
                      />
                    </span>
                    <figcaption>{m.deviceName} snapshot</figcaption>
                  </figure>
                ))}
                {readyClips.map((m) => {
                  const poster = readySnapshots.find((s) => s.deviceName === m.deviceName)
                  return (
                    <figure key={m.id} className="wd-latest-media-item">
                      <span className="wd-latest-media-frame wd-latest-clip-frame">
                        <video
                          className="wd-latest-thumb"
                          src={incidentMediaUrl(data.latestDetail!.groupId, m.id)}
                          poster={poster ? incidentMediaUrl(data.latestDetail!.groupId, poster.id) : undefined}
                          controls
                          preload="metadata"
                          aria-label={`${m.deviceName} clip`}
                        />
                        <span className="wd-latest-play" aria-hidden="true">▶</span>
                      </span>
                      <figcaption>{m.deviceName} clip</figcaption>
                    </figure>
                  )
                })}
              </div>
            ) : (
              <span className="wd-latest-thumb wd-latest-thumb-empty" aria-hidden="true">
                <Icon name="video" size={30} />
              </span>
            )}
            {pendingMedia.length > 0 ? (
              <span className="wd-home-status-sub">
                {pendingMedia.map((m) => `${m.deviceName} ${m.kind} ${m.status}`).join(' · ')}
              </span>
            ) : null}
            <button
              type="button"
              className="wd-latest-report"
              onClick={() => onViewReport(latest.groupId)}
            >
              View report
              <Icon name="chevron" size={16} />
            </button>
          </article>
        ) : (
          <div className="wd-state wd-state-empty">
            <p className="wd-state-title">No incidents yet</p>
            <p className="wd-state-sub">
              When a device reports activity, the report will appear here.
            </p>
          </div>
        )}
      </section>
    </div>
  )
}

export default HomeDashboard

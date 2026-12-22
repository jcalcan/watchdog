import { useCallback, useEffect, useMemo, useState } from 'react'
import DeviceList from './components/DeviceList'
import DeviceHealthChart from './components/DeviceHealthChart'
import AlertsFeed from './components/AlertsFeed'
import NotificationSettings from './components/NotificationSettings'
import HealthAttention from './components/HealthAttention'
import SnoozeBar from './components/SnoozeBar'
import IncidentVault from './components/IncidentVault'
import OnboardingChecklist from './components/OnboardingChecklist'
import AppShell from './components/AppShell'
import StatCard from './components/StatCard'
import StatusPill from './components/StatusPill'
import Footer from './components/Footer'
import SignIn from './screens/SignIn'
import LinkScreen from './screens/LinkScreen'
import RingLinkCallback from './screens/RingLinkCallback'
import {
  fetchLinkStatus,
  fetchMe,
  isRemoved,
  isSessionExpired,
  LinkState,
  signOut,
  type Alert,
  type Device,
  type LinkState as LinkStateType,
  type Me,
} from './api/watchdog'
import './App.css'

/** Link-health pill for the summary card, from the real link state. */
function linkHealthPill(linkState: LinkStateType | null) {
  switch (linkState) {
    case LinkState.Claimed:
      return <StatusPill tone="ok" dot>Healthy</StatusPill>
    case LinkState.Awaiting:
      return <StatusPill tone="warn" dot>Linking</StatusPill>
    case LinkState.NeedsRelink:
      return <StatusPill tone="danger" dot>Needs relink</StatusPill>
    case LinkState.Unlinked:
      return <StatusPill tone="neutral" dot>Not linked</StatusPill>
    default:
      return null
  }
}

/** True when an ISO timestamp falls on the local calendar day of `now`. */
function isToday(iso: string, now: Date): boolean {
  const d = new Date(iso)
  return (
    d.getFullYear() === now.getFullYear() &&
    d.getMonth() === now.getMonth() &&
    d.getDate() === now.getDate()
  )
}

type AuthState =
  | { status: 'checking' }
  | { status: 'signed-out'; message: string | null }
  | { status: 'signed-in'; me: Me }

const SESSION_EXPIRED_MESSAGE = 'Your session expired. Please sign in again.'

/**
 * Watchdog dashboard shell. Decides between the sign-in screen (R1) and the
 * authenticated dashboard (devices + health + Ring link). A 401 from any data
 * call routes the user back to sign-in with a "your session expired" message,
 * handled centrally via `handleSessionExpired`.
 */
function App() {
  const [auth, setAuth] = useState<AuthState>({ status: 'checking' })
  const [selectedDevice, setSelectedDevice] = useState<Device | null>(null)

  // Ring link state, loaded from GET /api/ring/link-status once signed in.
  // Null while unknown/loading so the Link screen can show a loading state.
  const [linkState, setLinkState] = useState<LinkState | null>(null)

  // Loaded data lifted from the feeds, used ONLY to derive real summary stats.
  const [devices, setDevices] = useState<Device[] | null>(null)
  const [alerts, setAlerts] = useState<Alert[] | null>(null)

  const handleDevicesChange = useCallback((d: Device[]) => setDevices(d), [])
  const handleAlertsChange = useCallback((a: Alert[]) => setAlerts(a), [])

  const handleSessionExpired = useCallback(() => {
    setSelectedDevice(null)
    setDevices(null)
    setAlerts(null)
    setAuth({ status: 'signed-out', message: SESSION_EXPIRED_MESSAGE })
  }, [])

  // Summary stats, derived from real loaded data only (never invented). A stat
  // whose source has not loaded is omitted rather than shown as a fake number.
  const stats = useMemo(() => {
    const now = new Date()
    const active = devices?.filter((d) => !isRemoved(d)) ?? null
    const devicesOnline =
      active == null ? null : `${active.filter((d) => d.lastOnlineState === true).length}/${active.length}`
    const alertsToday = alerts == null ? null : alerts.filter((a) => isToday(a.createdAt, now)).length
    const incidentsToday =
      alerts == null
        ? null
        : new Set(alerts.filter((a) => isToday(a.createdAt, now)).map((a) => a.groupId)).size
    return { devicesOnline, alertsToday, incidentsToday }
  }, [devices, alerts])

  useEffect(() => {
    const controller = new AbortController()
    fetchMe(controller.signal)
      .then((me) => {
        if (controller.signal.aborted) return
        setAuth(
          me
            ? { status: 'signed-in', me }
            : { status: 'signed-out', message: null },
        )
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) return
        if (isSessionExpired(err)) {
          setAuth({ status: 'signed-out', message: SESSION_EXPIRED_MESSAGE })
          return
        }
        setAuth({ status: 'signed-out', message: null })
      })
    return () => controller.abort()
  }, [])

  // Load the Ring link state once signed in. A 401 routes back to sign-in.
  useEffect(() => {
    if (auth.status !== 'signed-in') return
    const controller = new AbortController()
    fetchLinkStatus(controller.signal)
      .then((status) => {
        if (!controller.signal.aborted) setLinkState(status.state)
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) return
        if (isSessionExpired(err)) {
          handleSessionExpired()
        }
        // Other errors leave linkState null; the Link screen shows "unavailable".
      })
    return () => controller.abort()
  }, [auth.status, handleSessionExpired])

  async function handleSignOut() {
    try {
      await signOut()
    } catch {
      // Even if the call fails, drop the client-side session view.
    }
    setSelectedDevice(null)
    setLinkState(null)
    setDevices(null)
    setAlerts(null)
    setAuth({ status: 'signed-out', message: null })
  }

  if (auth.status === 'checking') {
    return (
      <div className="wd-shell">
        <main className="wd-content">
          <p className="wd-state wd-state-loading">Loading…</p>
        </main>
        <Footer />
      </div>
    )
  }

  // Account Link URL (the registered Ring Account Link URL is /ring/link). Ring
  // redirects the browser here with ?nonce&time. The callback screen reads them,
  // signs the user in if needed (preserving the params), then completes the link.
  if (window.location.pathname === '/ring/link') {
    return <RingLinkCallback signedIn={auth.status === 'signed-in'} />
  }

  if (auth.status === 'signed-out') {
    return <SignIn sessionExpiredMessage={auth.message} />
  }

  return (
    <AppShell
      linkState={linkState}
      onSignOut={handleSignOut}
      title="Dashboard"
      subtitle="Device health and verified alerts for your linked Ring account."
    >
      {/* Summary stats — real data only; a stat with no source is omitted. */}
      <section className="wd-stats" aria-label="Summary">
        {stats.devicesOnline != null ? (
          <StatCard label="Devices online" value={stats.devicesOnline} />
        ) : null}
        {stats.alertsToday != null ? (
          <StatCard label="Alerts today" value={stats.alertsToday} />
        ) : null}
        {stats.incidentsToday != null ? (
          <StatCard label="Incidents today" value={stats.incidentsToday} />
        ) : null}
        {linkHealthPill(linkState) != null ? (
          <StatCard label="Ring link" value={linkHealthPill(linkState)} />
        ) : null}
      </section>

      <OnboardingChecklist onSessionExpired={handleSessionExpired} onSignOut={handleSignOut} />

      {linkState === null ? (
        <section className="wd-card" aria-label="Ring link">
          <p className="wd-state wd-state-loading">Loading Ring link status…</p>
        </section>
      ) : (
        <LinkScreen
          linkState={linkState}
          onUnlinked={() => setLinkState(LinkState.Unlinked)}
        />
      )}

      <SnoozeBar devices={devices ?? []} onSessionExpired={handleSessionExpired} />

      <AlertsFeed
        onSessionExpired={handleSessionExpired}
        onAlertsChange={handleAlertsChange}
      />

      <HealthAttention onSessionExpired={handleSessionExpired} />

      <IncidentVault devices={devices ?? []} onSessionExpired={handleSessionExpired} />

      <NotificationSettings
        devices={devices ?? []}
        onSessionExpired={handleSessionExpired}
      />

      <div className="wd-grid-2">
        <section className="wd-card wd-devices" aria-label="Devices">
          <div className="wd-card-head">
            <h2>Devices</h2>
          </div>
          <DeviceList
            selectedDeviceId={selectedDevice?.id ?? null}
            onSelect={setSelectedDevice}
            onSessionExpired={handleSessionExpired}
            linkState={linkState}
            onDevicesChange={handleDevicesChange}
          />
        </section>

        <section className="wd-card wd-health" aria-label="Health history">
          {selectedDevice ? (
            <DeviceHealthChart
              deviceId={selectedDevice.id}
              deviceName={selectedDevice.name}
              onSessionExpired={handleSessionExpired}
            />
          ) : (
            <div className="wd-state wd-state-empty">
              <p className="wd-state-title">Select a device</p>
              <p className="wd-state-sub">Choose a device to see its health history.</p>
            </div>
          )}
        </section>
      </div>
    </AppShell>
  )
}

export default App

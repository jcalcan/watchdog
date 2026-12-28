import { useCallback, useEffect, useState } from 'react'
import DeviceList from './components/DeviceList'
import DeviceHealthChart from './components/DeviceHealthChart'
import AlertsFeed from './components/AlertsFeed'
import NotificationSettings from './components/NotificationSettings'
import AccountDangerZone from './components/AccountDangerZone'
import HealthAttention from './components/HealthAttention'
import SnoozeBar from './components/SnoozeBar'
import IncidentVault from './components/IncidentVault'
import OnboardingChecklist from './components/OnboardingChecklist'
import HomeDashboard, { type DashboardTab } from './components/HomeDashboard'
import AppShell from './components/AppShell'
import Footer from './components/Footer'
import SignIn from './screens/SignIn'
import BetaInvite from './screens/BetaInvite'
import BetaPanel from './components/BetaPanel'
import CaregiverPanel from './components/CaregiverPanel'
import CaregiverInvite from './screens/CaregiverInvite'
import LinkScreen from './screens/LinkScreen'
import RingLinkCallback from './screens/RingLinkCallback'
import { LandingPage, PrivacyPage, SupportPage, TermsPage } from './screens/PublicPages'
import {
  fetchLinkStatus,
  fetchMe,
  isSessionExpired,
  LinkState,
  signOut,
  type Device,
  type Me,
} from './api/watchdog'
import './App.css'

type AuthState =
  | { status: 'checking' }
  | { status: 'signed-out'; message: string | null }
  | { status: 'signed-in'; me: Me }

const SESSION_EXPIRED_MESSAGE = 'Your session expired. Please sign in again.'

const TAB_TITLES: Record<DashboardTab, { title: string; subtitle?: string }> = {
  home: { title: 'Home' },
  alerts: { title: 'Alerts', subtitle: 'Verified alerts from your Ring devices.' },
  devices: { title: 'Devices', subtitle: 'Health and history for each device.' },
  vault: { title: 'Incident Vault', subtitle: 'Reports with timeline, photos, and clips.' },
  settings: { title: 'Settings', subtitle: 'Alerts, phone notifications, and your account.' },
}

function tabFromHash(): DashboardTab {
  const hash = window.location.hash.replace('#', '')
  return hash === 'alerts' || hash === 'devices' || hash === 'vault' || hash === 'settings'
    ? hash
    : 'home'
}

/**
 * Watchdog dashboard: tabbed shell (Home / Alerts / Devices / Vault /
 * Settings). Home is one-glance status; each full section lives in its tab
 * so the phone view never becomes one long scroll. A 401 from any data call
 * routes back to sign-in via `handleSessionExpired`.
 */
function App() {
  const [auth, setAuth] = useState<AuthState>({ status: 'checking' })
  const [tab, setTab] = useState<DashboardTab>(() =>
    typeof window === 'undefined' ? 'home' : tabFromHash(),
  )
  const [selectedDevice, setSelectedDevice] = useState<Device | null>(null)
  const [focusIncident, setFocusIncident] = useState<string | null>(null)

  // Ring link state, loaded from GET /api/ring/link-status once signed in.
  const [linkState, setLinkState] = useState<LinkState | null>(null)
  // Devices lifted from Home/Devices so Vault filters and Settings can use them.
  const [devices, setDevices] = useState<Device[] | null>(null)

  const handleDevicesChange = useCallback((d: Device[]) => {
    setDevices(d)
    // Keep the selected device in sync with the refreshed list so the health
    // chart and the device card always read the same proven power type.
    setSelectedDevice((prev) => (prev ? d.find((x) => x.id === prev.id) ?? prev : prev))
  }, [])

  const handleSessionExpired = useCallback(() => {
    setSelectedDevice(null)
    setDevices(null)
    setAuth({ status: 'signed-out', message: SESSION_EXPIRED_MESSAGE })
  }, [])

  const changeTab = useCallback((next: DashboardTab) => {
    setTab(next)
    if (window.location.hash !== `#${next}`) {
      window.history.replaceState(null, '', `#${next}`)
    }
    window.scrollTo({ top: 0 })
  }, [])

  useEffect(() => {
    const onHash = () => setTab(tabFromHash())
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])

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
    setFocusIncident(null)
    changeTab('home')
    setAuth({ status: 'signed-out', message: null })
  }

  function handleAccountDeleted() {
    setSelectedDevice(null)
    setLinkState(null)
    setDevices(null)
    setFocusIncident(null)
    changeTab('home')
    setAuth({
      status: 'signed-out',
      message: 'Your Watchdog account and household data were deleted.',
    })
  }

  // Public pages: landing at root for signed-out visitors, legal/support for
  // everyone (Ring listing URLs). Signed-in root stays the dashboard.
  const path = window.location.pathname
  if (path === '/privacy') return <PrivacyPage />
  if (path === '/terms') return <TermsPage />
  if (path === '/support') return <SupportPage />
  if (path === '/beta') return <BetaInvite />
  if (path === '/caregiver') return <CaregiverInvite />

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

  // Account Link URL (the registered Ring Account Link URL is /ring/link).
  if (window.location.pathname === '/ring/link') {
    return <RingLinkCallback signedIn={auth.status === 'signed-in'} />
  }

  if (auth.status === 'signed-out') {
    // Root is the public landing page; sign-in lives at /signin. A session
    // expiry message still lands on sign-in so the user can get back in.
    if (path === '/' && !auth.message) return <LandingPage />
    return <SignIn sessionExpiredMessage={auth.message} />
  }

  const role = auth.me.role ?? 'owner'
  const isCaregiver = role === 'caregiver'
  const permissions = auth.me.permissions ?? {
    canViewAlerts: true, canViewHealth: true, canViewVault: true, canReceiveAlerts: true,
  }
  const head = TAB_TITLES[tab]
  const currentSelectedDevice = selectedDevice
    ? devices?.find((d) => d.id === selectedDevice.id) ?? selectedDevice
    : null

  return (
    <AppShell
      linkState={linkState}
      onSignOut={handleSignOut}
      title={head.title}
      subtitle={head.subtitle}
      tab={tab}
      onTabChange={changeTab}
    >
      {tab === 'home' ? (
        <>
          {!isCaregiver ? (
            <OnboardingChecklist onSessionExpired={handleSessionExpired} onSignOut={handleSignOut} />
          ) : null}
          <HomeDashboard
            linkState={linkState}
            onNavigate={changeTab}
            onViewReport={(groupId) => {
              setFocusIncident(groupId)
              changeTab('vault')
            }}
            onSessionExpired={handleSessionExpired}
            onDevicesChange={handleDevicesChange}
          />
        </>
      ) : null}

      {tab === 'alerts' && permissions.canViewAlerts ? (
        <AlertsFeed
          onSessionExpired={handleSessionExpired}
          onOpenIncident={(groupId) => {
            setFocusIncident(groupId)
            changeTab('vault')
          }}
        />
      ) : null}

      {tab === 'devices' && permissions.canViewHealth ? (
        <>
          <HealthAttention onSessionExpired={handleSessionExpired} />
          <div className="wd-grid-2">
            <section className="wd-card wd-devices" aria-label="Devices">
              <div className="wd-card-head">
                <h2>Devices</h2>
              </div>
              <DeviceList
                selectedDeviceId={currentSelectedDevice?.id ?? null}
                onSelect={setSelectedDevice}
                onSessionExpired={handleSessionExpired}
                linkState={linkState}
                onDevicesChange={handleDevicesChange}
              />
            </section>

            <section className="wd-card wd-health" aria-label="Health history">
              {currentSelectedDevice ? (
                <DeviceHealthChart
                  deviceId={currentSelectedDevice.id}
                  deviceName={currentSelectedDevice.name}
                  powerType={currentSelectedDevice.powerType}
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
        </>
      ) : null}

      {tab === 'vault' && permissions.canViewVault ? (
        <IncidentVault
          key={focusIncident ?? 'vault'}
          devices={devices ?? []}
          onSessionExpired={handleSessionExpired}
          initialGroupId={focusIncident}
        />
      ) : null}

      {tab === 'settings' ? (
        <>
          {!isCaregiver ? (
            <OnboardingChecklist onSessionExpired={handleSessionExpired} onSignOut={handleSignOut} />
          ) : null}
          {isCaregiver ? null : linkState === null ? (
            <section className="wd-card" aria-label="Ring link">
              <p className="wd-state wd-state-loading">Loading Ring link status…</p>
            </section>
          ) : (
            <LinkScreen
              linkState={linkState}
              onUnlinked={() => setLinkState(LinkState.Unlinked)}
            />
          )}
          {!isCaregiver ? (
            <>
              <SnoozeBar devices={devices ?? []} onSessionExpired={handleSessionExpired} />
              <NotificationSettings
                devices={devices ?? []}
                onSessionExpired={handleSessionExpired}
              />
            </>
          ) : null}
          <CaregiverPanel role={role} onSessionExpired={handleSessionExpired} />
          <BetaPanel onSessionExpired={handleSessionExpired} />
          <section className="wd-card" aria-label="Account">
            <div className="wd-card-head">
              <h2>Account</h2>
            </div>
            <button type="button" className="wd-btn wd-btn-secondary" onClick={handleSignOut}>
              Sign out
            </button>
          </section>
          {!isCaregiver ? (
            <AccountDangerZone
              onSessionExpired={handleSessionExpired}
              onDeleted={handleAccountDeleted}
            />
          ) : null}
        </>
      ) : null}
    </AppShell>
  )
}

export default App

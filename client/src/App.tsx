import { useCallback, useEffect, useState } from 'react'
import DeviceList from './components/DeviceList'
import DeviceHealthChart from './components/DeviceHealthChart'
import AlertsFeed from './components/AlertsFeed'
import Footer from './components/Footer'
import SignIn from './screens/SignIn'
import LinkScreen from './screens/LinkScreen'
import RingLinkCallback from './screens/RingLinkCallback'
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

  const handleSessionExpired = useCallback(() => {
    setSelectedDevice(null)
    setAuth({ status: 'signed-out', message: SESSION_EXPIRED_MESSAGE })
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
    setAuth({ status: 'signed-out', message: null })
  }

  if (auth.status === 'checking') {
    return (
      <div className="wd-app">
        <main className="wd-main wd-main-single">
          <p className="wd-status">Loading…</p>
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
    <div className="wd-app">
      <header className="wd-header">
        <div>
          <h1>Watchdog for Ring</h1>
          <p className="wd-subtitle">Health Guardian — device status and history</p>
        </div>
        <button type="button" className="wd-signout" onClick={handleSignOut}>
          Sign out
        </button>
      </header>

      {linkState === null ? (
        <section className="wd-panel" aria-label="Ring link">
          <p className="wd-status">Loading Ring link status…</p>
        </section>
      ) : (
        <LinkScreen
          linkState={linkState}
          onUnlinked={() => setLinkState(LinkState.Unlinked)}
        />
      )}

      <AlertsFeed onSessionExpired={handleSessionExpired} />

      <main className="wd-main">
        <section className="wd-panel wd-panel-devices" aria-label="Devices">
          <h2>Devices</h2>
          <DeviceList
            selectedDeviceId={selectedDevice?.id ?? null}
            onSelect={setSelectedDevice}
            onSessionExpired={handleSessionExpired}
            linkState={linkState}
          />
        </section>

        <section className="wd-panel wd-panel-chart" aria-label="Health history">
          {selectedDevice ? (
            <DeviceHealthChart
              deviceId={selectedDevice.id}
              deviceName={selectedDevice.name}
              onSessionExpired={handleSessionExpired}
            />
          ) : (
            <p className="wd-status">Select a device to see its health history.</p>
          )}
        </section>
      </main>

      <Footer />
    </div>
  )
}

export default App

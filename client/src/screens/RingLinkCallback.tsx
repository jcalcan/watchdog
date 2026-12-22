import { useEffect, useRef, useState } from 'react'
import Footer from '../components/Footer'
import SignIn from './SignIn'
import { PENDING_CLAIM_KEY } from '../components/OnboardingChecklist'
import {
  completeRingLink,
  isSessionExpired,
  type CompleteLinkResult,
} from '../api/watchdog'

/**
 * Account Link URL handler (the registered Ring Account Link URL is
 * https://watchdog-staging.onrender.com/ring/link). Ring redirects the customer's
 * browser here with ?nonce=…&time=… after they authorize in the Ring app.
 *
 * Flow:
 *  - Read nonce + time (ms) from the query string once on mount.
 *  - If the user is signed OUT, show the sign-in screen but PRESERVE nonce/time
 *    (they stay in the URL, so after the magic-link round-trip the browser lands
 *    back on /ring/link with the same params and completion resumes).
 *  - If signed IN, POST { nonce, timeMs } to /auth/ring/complete (session + CSRF).
 *  - On success, strip nonce/time from the visible URL (history.replaceState) so a
 *    refresh does not replay a spent nonce, and show the linked state.
 *
 * The nonce is never logged.
 */
export default function RingLinkCallback({ signedIn }: { signedIn: boolean }) {
  // Parse the params once; keep them even after we clean the URL on success.
  const paramsRef = useRef<{ nonce: string | null; timeMs: number | null }>(
    (() => {
      const q = new URLSearchParams(window.location.search)
      const nonce = q.get('nonce')
      const timeRaw = q.get('time')
      const timeMs = timeRaw != null && /^\d+$/.test(timeRaw) ? Number(timeRaw) : null
      return { nonce, timeMs }
    })(),
  )

  type State =
    | { kind: 'idle' }
    | { kind: 'missing' }
    | { kind: 'loading' }
    | { kind: 'linked' }
    | { kind: 'expired' }
    | { kind: 'failed' }
    | { kind: 'session-expired' }

  const { nonce, timeMs } = paramsRef.current
  const [state, setState] = useState<State>(
    nonce == null || timeMs == null ? { kind: 'missing' } : { kind: 'idle' },
  )

  // Guard so the completion runs AT MOST once; a state-driven re-render must not
  // re-fire it or cancel the in-flight request.
  const startedRef = useRef(false)

  useEffect(() => {
    if (!signedIn) return
    if (nonce == null || timeMs == null) return
    if (startedRef.current) return
    startedRef.current = true

    setState({ kind: 'loading' })
    completeRingLink(nonce, timeMs)
      .then((result: CompleteLinkResult) => {
        if (result === 'linked') {
          sessionStorage.removeItem(PENDING_CLAIM_KEY)
          // Strip nonce/time from the visible URL so a refresh cannot replay the
          // (now spent) nonce. Keeps the /ring/link path for refresh behavior.
          window.history.replaceState(null, '', '/ring/link')
          setState({ kind: 'linked' })
        } else if (result === 'expired') {
          setState({ kind: 'expired' })
        } else {
          setState({ kind: 'failed' })
        }
      })
      .catch((err: unknown) => {
        setState(isSessionExpired(err) ? { kind: 'session-expired' } : { kind: 'failed' })
      })
  }, [signedIn, nonce, timeMs])

  // Signed out (and we have params to preserve): sign in first. Pass the pending
  // /ring/link?nonce&time as the return path so the backend binds it to the
  // magic-link token; the verified link then redirects back here and completion
  // resumes even if the email is opened in another tab or on another device.
  if (!signedIn && state.kind !== 'missing') {
    // Remember a claim is pending in this browser so the dashboard can warn
    // instead of silently showing an empty, wrong-email household.
    sessionStorage.setItem(PENDING_CLAIM_KEY, '1')
    const pendingReturnPath = `/ring/link${window.location.search}`
    return (
      <SignIn
        sessionExpiredMessage="Sign in to finish connecting your Ring account."
        returnPath={pendingReturnPath}
      />
    )
  }
  if (state.kind === 'session-expired') {
    return <SignIn sessionExpiredMessage="Your session expired. Sign in again to finish linking." />
  }

  return (
    <div className="wd-auth-screen">
      <main className="wd-auth-main">
        <section className="wd-card wd-auth-card" aria-label="Connecting your Ring account">
          <div className="wd-card-head">
            <h2>Connecting your Ring account</h2>
          </div>
          {state.kind === 'missing' && (
            <p className="wd-state">
              This link is missing its verification details. Start linking again from the Ring app.
            </p>
          )}
          {state.kind === 'loading' && <p className="wd-state wd-state-loading">Finishing the connection…</p>}
          {state.kind === 'linked' && (
            <>
              <p className="wd-state wd-link-connected">
                Your Ring account is connected. Next step: enable phone alerts
                so incidents reach this phone, one alert per incident.
              </p>
              <a className="wd-btn wd-btn-primary" href="/">
                Continue to phone alerts
              </a>
            </>
          )}
          {state.kind === 'expired' && (
            <p className="wd-state wd-state-error">
              This connection link has expired. Start linking again from the Ring app.
            </p>
          )}
          {state.kind === 'failed' && (
            <p className="wd-state wd-state-error">
              We couldn’t finish connecting your Ring account. Please try again.
            </p>
          )}
        </section>
      </main>
      <Footer />
    </div>
  )
}

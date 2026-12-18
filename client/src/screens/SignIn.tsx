import { useState, type FormEvent } from 'react'
import { requestMagicLink } from '../api/watchdog'
import Footer from '../components/Footer'

interface SignInProps {
  /**
   * When the user arrived here because a data call returned 401, this message
   * explains that the session expired. Null on a fresh visit.
   */
  sessionExpiredMessage?: string | null
  /**
   * Pending app-local path to resume after the magic-link round-trip (e.g.
   * "/ring/link?nonce=…&time=…"). Forwarded to the backend so it binds to the
   * token and the verified link redirects back here, resuming the Ring claim
   * even when the email is opened in another tab or device.
   */
  returnPath?: string | null
}

type Status = 'idle' | 'loading' | 'sent' | 'error'

/**
 * R1 — Magic-link sign-in screen. The user enters an email and submits; the
 * backend always answers 202 and never reveals whether the account exists, so
 * after a successful POST we show a NEUTRAL confirmation regardless of the
 * result. Loading and error states are surfaced too. A genuine network failure
 * (not a backend response) is the only thing that shows the error state.
 */
export function SignIn({ sessionExpiredMessage, returnPath }: SignInProps) {
  const [email, setEmail] = useState('')
  const [status, setStatus] = useState<Status>('idle')

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setStatus('loading')
    try {
      await requestMagicLink(email, returnPath ?? undefined)
      // Neutral outcome: we never branch on whether the account exists.
      setStatus('sent')
    } catch {
      // Only reached when the request itself could not be made (network error).
      setStatus('error')
    }
  }

  return (
    <div className="wd-app">
      <header className="wd-header">
        <h1>Watchdog for Ring</h1>
        <p className="wd-subtitle">Sign in to your dashboard</p>
      </header>

      <main className="wd-main wd-main-single">
        <section className="wd-panel wd-panel-auth" aria-label="Sign in">
          {sessionExpiredMessage ? (
            <p className="wd-status wd-error" role="status">
              {sessionExpiredMessage}
            </p>
          ) : null}

          {status === 'sent' ? (
            <p className="wd-status" role="status">
              If that email can sign in, a link is on its way.
            </p>
          ) : (
            <form className="wd-form" onSubmit={handleSubmit}>
              <label className="wd-field">
                <span>Email</span>
                <input
                  type="email"
                  name="email"
                  required
                  autoComplete="email"
                  value={email}
                  disabled={status === 'loading'}
                  onChange={(event) => setEmail(event.target.value)}
                />
              </label>

              {status === 'error' ? (
                <p className="wd-status wd-error" role="alert">
                  Something went wrong sending your link. Please try again.
                </p>
              ) : null}

              <button type="submit" disabled={status === 'loading'}>
                {status === 'loading' ? 'Sending…' : 'Send sign-in link'}
              </button>
            </form>
          )}
        </section>
      </main>

      <Footer />
    </div>
  )
}

export default SignIn

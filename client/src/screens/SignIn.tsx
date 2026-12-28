import { useState, type FormEvent } from 'react'
import {
  InvalidSignInCodeError,
  requestMagicLink,
  verifySignInCode,
} from '../api/watchdog'
import Footer from '../components/Footer'

interface SignInProps {
  /**
   * When the user arrived here because a data call returned 401, this message
   * explains that the session expired. Null on a fresh visit.
   */
  sessionExpiredMessage?: string | null
  /**
   * Pending app-local path to resume after sign-in (e.g.
   * "/ring/link?nonce=…&time=…"). Forwarded to the backend so it binds to the
   * token; both the magic link and the sign-in code then land back here,
   * resuming the Ring claim even when the email is opened in another tab or
   * device.
   */
  returnPath?: string | null
  /** Beta invite code from an invite link, bound to the invited email. */
  inviteCode?: string | null
}

type Status = 'idle' | 'loading' | 'sent' | 'error'
type CodeStatus = 'idle' | 'verifying' | 'invalid' | 'error'

/**
 * R1 — Passwordless sign-in screen. The user enters an email; the backend
 * emails BOTH a magic link and a 6-digit code and always answers 202 without
 * revealing whether the account exists, so the confirmation stays NEUTRAL.
 *
 * The code entry matters for the installed PWA: a magic link tapped in email
 * opens the system browser, where the session does not transfer back to the
 * home-screen app. Typing the code here signs in inside the app itself.
 */
export function SignIn({ sessionExpiredMessage, returnPath, inviteCode }: SignInProps) {
  const [email, setEmail] = useState('')
  const [status, setStatus] = useState<Status>('idle')
  const [code, setCode] = useState('')
  const [codeStatus, setCodeStatus] = useState<CodeStatus>('idle')

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setStatus('loading')
    try {
      await requestMagicLink(email.trim(), returnPath ?? undefined, inviteCode ?? undefined)
      // Neutral outcome: we never branch on whether the account exists.
      setStatus('sent')
    } catch {
      // Only reached when the request itself could not be made (network error).
      setStatus('error')
    }
  }

  async function handleCodeSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setCodeStatus('verifying')
    try {
      const boundReturnPath = await verifySignInCode(email.trim(), code)
      // Session cookie is set in this app/browser now. Reload into the bound
      // return path (e.g. a pending Ring claim) or the dashboard so the app
      // re-checks the session and renders signed in.
      window.location.assign(boundReturnPath ?? '/')
    } catch (err) {
      setCodeStatus(err instanceof InvalidSignInCodeError ? 'invalid' : 'error')
    }
  }

  return (
    <div className="wd-auth-screen">
      <main className="wd-auth-main">
        <section className="wd-card wd-auth-card" aria-label="Sign in">
          <div className="wd-card-head">
            <h2>{inviteCode?.startsWith('care_') ? 'Accept caregiver invite' : inviteCode ? 'Join the Watchdog beta' : returnPath?.startsWith('/ring/link') ? 'One step left' : 'Sign in to Watchdog'}</h2>
          </div>
          {returnPath?.startsWith('/ring/link') ? (
            <p className="wd-state-sub">
              Ring is ready to connect. Enter the email you want for Watchdog
              alerts, then use the code we send. You will land back here and
              linking finishes automatically. Use the same email every time,
              accounts are never merged automatically.
            </p>
          ) : null}

          {inviteCode ? (
            <p className="wd-state-sub">
              Use the exact email this invite was sent to. We email a sign-in
              code, no password.{' '}
              {inviteCode.startsWith('care_')
                ? 'After signing in, you will see the home shared with you.'
                : 'After signing in, the setup checklist walks you through connecting Ring and choosing which devices to share.'}
            </p>
          ) : null}
          {sessionExpiredMessage ? (
            <p className="wd-state wd-state-error" role="status">
              {sessionExpiredMessage}
            </p>
          ) : null}

          {status === 'sent' ? (
            <>
              <p className="wd-state" role="status">
                If that email can sign in, a code and link are on their way.
                Enter the 6-digit code here, or use the link in the email.
              </p>
              <form className="wd-form" onSubmit={handleCodeSubmit}>
                <label className="wd-field">
                  <span>Sign-in code</span>
                  <input
                    type="text"
                    name="code"
                    required
                    inputMode="numeric"
                    autoComplete="one-time-code"
                    pattern="[0-9]{6}"
                    maxLength={6}
                    placeholder="123456"
                    value={code}
                    disabled={codeStatus === 'verifying'}
                    onChange={(event) =>
                      setCode(event.target.value.replace(/[^0-9]/g, ''))
                    }
                  />
                </label>

                {codeStatus === 'invalid' ? (
                  <p className="wd-state wd-state-error" role="alert">
                    That code is invalid or expired. Check it and try again,
                    or request a new one.
                  </p>
                ) : null}
                {codeStatus === 'error' ? (
                  <p className="wd-state wd-state-error" role="alert">
                    Something went wrong checking your code. Please try again.
                  </p>
                ) : null}

                <button
                  type="submit"
                  className="wd-btn wd-btn-primary"
                  disabled={codeStatus === 'verifying' || code.length !== 6}
                >
                  {codeStatus === 'verifying' ? 'Signing in…' : 'Sign in with code'}
                </button>
              </form>
              <p className="wd-state-sub">
                No code after a minute, wrong email, or code expired? Check spam, then{' '}
                <button
                  type="button"
                  className="wd-btn"
                  onClick={() => { setStatus('idle'); setCode(''); setCodeStatus('idle') }}
                >
                  change email or request a new code
                </button>
              </p>
            </>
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
                <p className="wd-state wd-state-error" role="alert">
                  Something went wrong sending your code. Please try again.
                </p>
              ) : null}

              <button type="submit" className="wd-btn wd-btn-primary" disabled={status === 'loading'}>
                {status === 'loading' ? 'Sending…' : 'Send sign-in code'}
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

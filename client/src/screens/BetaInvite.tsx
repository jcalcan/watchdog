import SignIn from './SignIn'
import Footer from '../components/Footer'

/**
 * Beta invite landing (/beta?code=…). Explains the Ring staging share steps
 * honestly before sign-in: the invite only works for the invited email, and
 * connecting Ring happens through Ring's own sharing screen, where the tester
 * picks exactly which devices Watchdog may see. Watchdog is an independent
 * beta, not endorsed by Ring, and only plan-covered devices can be shared.
 */
export function BetaInvite() {
  const code = new URLSearchParams(window.location.search).get('code')

  if (!code) {
    return (
      <div className="wd-auth-screen">
        <main className="wd-auth-main">
          <section className="wd-card wd-auth-card" aria-label="Beta invite">
            <div className="wd-card-head">
              <h2>Watchdog beta is invite only</h2>
            </div>
            <p className="wd-state-sub">
              This link is missing its invite code. Open the full invite link
              you were sent, or ask for a new one. Invites are tied to one
              email address, work once, and expire.
            </p>
            <p className="wd-state-sub">
              Already a tester? <a href="/signin">Sign in</a>.
            </p>
          </section>
        </main>
        <Footer />
      </div>
    )
  }

  return (
    <>
      <section className="wd-card" aria-label="How beta setup works">
        <div className="wd-card-head">
          <h2>Before you sign in</h2>
        </div>
        <ol className="wd-state-sub">
          <li>Sign in below with the exact email this invite was sent to. We email a code, no password.</li>
          <li>Follow the setup checklist. When it is time to connect Ring, Ring shows its own sharing screen.</li>
          <li>On that screen, pick the devices Watchdog may see. Only devices covered by your Ring plan can be shared.</li>
          <li>Turn on phone alerts, send the test alert, then trigger a device and watch one grouped alert arrive.</li>
        </ol>
        <p className="wd-state-sub">
          This is a small staging beta, not a public launch. Watchdog is an
          independent project and is not endorsed by Ring. You can unlink Ring,
          export your data, or delete your account at any time in Settings.
          Feedback you send in the app goes to the Watchdog team with your
          account email so we can follow up.
        </p>
      </section>
      <SignIn inviteCode={code} />
    </>
  )
}

export default BetaInvite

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
          <li>Open the Ring test link you were sent separately, tap Log in with Ring, and sign in with the exact email this invite was sent to. This authorizes your Ring account for the staging beta. There is no Add by email step.</li>
          <li>Open the Ring app, go to the Ring Appstore, open Watchdog, and share devices on Ring's own sharing screen. Start with a few plan covered devices, you can add more later. If Watchdog is not visible, step 1 is not finished for that Ring account.</li>
          <li>Sign in below with that same exact email. We email a 6 digit code, no password. Use the code here, especially in the installed app, because email links open your browser.</li>
          <li>Follow the setup checklist, install Watchdog if prompted, turn on phone alerts, and send the test alert.</li>
          <li>Trigger a device, watch one grouped alert arrive, then send feedback in Settings, Beta feedback.</li>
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

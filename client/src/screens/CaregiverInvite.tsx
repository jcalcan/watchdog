import SignIn from './SignIn'
import Footer from '../components/Footer'

/**
 * Caregiver invite landing (/caregiver?code=…). Explicit consent copy: the
 * owner chose to share, access is view only, owner can revoke anytime, and
 * no Ring account is needed.
 */
export function CaregiverInvite() {
  const code = new URLSearchParams(window.location.search).get('code')

  if (!code) {
    return (
      <div className="wd-auth-screen">
        <main className="wd-auth-main">
          <section className="wd-card wd-auth-card" aria-label="Caregiver invite">
            <div className="wd-card-head">
              <h2>Caregiver invite</h2>
            </div>
            <p className="wd-state-sub">
              This link is missing its invite code. Open the full invite link
              you were sent, or ask the owner for a new one. Invites are tied
              to one email address, work once, and expire.
            </p>
            <p className="wd-state-sub">
              Already have access? <a href="/signin">Sign in</a>.
            </p>
          </section>
        </main>
        <Footer />
      </div>
    )
  }

  return (
    <>
      <section className="wd-card" aria-label="How caregiver sharing works">
        <div className="wd-card-head">
          <h2>You were invited as a caregiver</h2>
        </div>
        <p className="wd-state-sub">
          The homeowner invited you to view their Watchdog alerts. You sign in
          with your own email, no Ring account and no password. Access is view
          only: you can see what the owner chose to share, and you cannot
          change settings or delete anything. The owner can remove your
          access at any time.
        </p>
        <p className="wd-state-sub">
          Sign in below with the exact email this invite was sent to. We email
          a 6 digit code. Watchdog is an independent project and is not
          endorsed by Ring.
        </p>
      </section>
      <SignIn inviteCode={code} />
    </>
  )
}

export default CaregiverInvite

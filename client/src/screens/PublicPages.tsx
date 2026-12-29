import Footer from '../components/Footer'

export const FOUNDING_LIST_URL = 'https://watchdog-for-ring.kit.com/founding-list'
export const SUPPORT_EMAIL = 'support@watchdogalerts.app'
// Production legal pages effective at public domain launch.
export const LEGAL_EFFECTIVE_DATE = 'December 26, 2026'

function PublicShell({ children }: { children: React.ReactNode }) {
  return (
    <div className="wd-public">
      <header className="wd-public-head">
        <a className="wd-public-brand" href="/">
          <img src="/icon-192.png" alt="" width={36} height={36} />
          <span>Watchdog</span>
        </a>
        <nav aria-label="Public">
          <a href="/support">Support</a>
          <a href="/privacy">Privacy</a>
          <a href="/terms">Terms</a>
          <a className="wd-public-signin" href="/signin">Sign in</a>
        </nav>
      </header>
      <main className="wd-public-main">{children}</main>
      <Footer />
    </div>
  )
}

const FEATURES = [
  {
    title: 'Verified Alerts',
    body: 'Motion and sensor events from your devices are grouped into one incident, so one event at your door sends one clear alert, not a barrage.',
  },
  {
    title: 'Snooze controls',
    body: 'Silence all alerts or one device for 30 minutes, an hour, or longer. Events still record, and alerts resume on their own.',
  },
  {
    title: 'Health Guardian',
    body: 'Know the moment a camera or doorbell goes offline, see when it last checked in, and get a back online message stating how long it was offline. Sensor battery and signal warnings included where Ring reports them.',
  },
  {
    title: 'Incident Vault',
    body: 'Each incident becomes a report with a timeline, snapshot, and clip when a camera captured one. Download the report package when you need to share what happened.',
  },
  {
    title: 'Family and caregiver sharing',
    body: 'Invite a family member or caregiver by email. They sign in to Watchdog with their own email, no Ring account needed, and get view only access to exactly what you choose, alerts, device health, or Incident Vault. Revoke access at any time, with immediate effect. No facial recognition.',
  },
]

export function LandingPage() {
  return (
    <PublicShell>
      <section className="wd-hero">
        <p className="wd-hero-kicker">For Ring camera, doorbell, and contact sensor owners</p>
        <h1>One clear alert. Proof when you need it.</h1>
        <p className="wd-hero-sub">
          Watchdog groups activity across your Ring devices into a single
          incident alert, watches device health, and keeps an incident report
          with photo and clip. Built for owners who muted their alerts
          because there were too many of them.
        </p>
        <div className="wd-hero-cta">
          <a className="wd-btn wd-btn-primary" href={FOUNDING_LIST_URL}>
            Join the founding list
          </a>
          <a className="wd-btn" href="/signin">Sign in</a>
        </div>
        <p className="wd-hero-note">
          Planned launch pricing: $0.99 per device per month through Ring
          billing, with a 3 day free trial that converts to paid unless
          cancelled before the trial ends. Sensors are free add ons. A Ring
          plan is required for shared devices. Joining the founding list is
          free, with no deposit. Watchdog is in development for the Ring
          Appstore and is not available to the public yet.
        </p>
      </section>

      <section className="wd-feature-grid" aria-label="Features">
        {FEATURES.map((f) => (
          <article key={f.title} className="wd-card wd-feature">
            <h2>{f.title}</h2>
            <p>{f.body}</p>
          </article>
        ))}
      </section>

      <section className="wd-card wd-public-note">
        <h2>Honest limits</h2>
        <ul>
          <li>A contact sensor has no camera, so sensor-only incidents are timeline reports with no photo or clip.</li>
          <li>Ring does not share camera or doorbell battery level or signal strength with Watchdog, so Watchdog cannot warn before a camera battery dies. Use the Ring app low battery alerts for that. Watchdog does alert when a camera goes offline and when it comes back.</li>
          <li>Phone alerts on iPhone require adding Watchdog to the Home Screen first. That is an Apple rule for web apps.</li>
          <li>Watchdog is an independent project and is not endorsed by Ring. Ring is a trademark of its owner.</li>
        </ul>
      </section>
    </PublicShell>
  )
}

function LegalPage({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <PublicShell>
      <article className="wd-card wd-legal">
        <h1>{title}</h1>
        <p className="wd-legal-date">Effective date: {LEGAL_EFFECTIVE_DATE}</p>
        {children}
      </article>
    </PublicShell>
  )
}

export function PrivacyPage() {
  return (
    <LegalPage title="Privacy Policy">
      <p>
        Watchdog is an independent project and is not endorsed by Ring. This
        policy describes what Watchdog collects when you link a Ring account
        and use the service, based on how the software actually works today.
      </p>
      <h2>What we collect</h2>
      <ul>
        <li>Your email address, used for passwordless sign-in codes and links, incident summary emails, and account notices. There is no password.</li>
        <li>Ring account link data: the Ring account identifier and the devices you choose to share, including device names and status.</li>
        <li>Ring access and refresh tokens, stored encrypted at rest with AES-256-GCM. Tokens are never sent to your browser.</li>
        <li>Device events Ring sends us, such as motion, doorbell press, contact sensor open and close, and online or offline changes, with timestamps.</li>
        <li>Device health samples we poll, such as online state and last check-in time, plus battery level and signal strength category for devices where Ring reports them, such as contact sensors. Ring does not report camera or doorbell battery level or signal strength to Watchdog.</li>
        <li>Incident snapshots and clips fetched from Ring for camera and doorbell incidents, stored for the Incident Vault.</li>
        <li>Web push subscription data from your browser if you enable phone alerts, and your notification preferences, quiet hours, mutes, and snoozes.</li>
        <li>During the invite-only beta, the email an invite was issued to and whether it was redeemed, plus any feedback you send in the app with your account email so we can follow up. Invite codes are stored only as hashes. Feedback is included in your data export and deleted with your account.</li>
        <li>Basic server logs for security and debugging. Logs do not include Ring tokens, sign-in codes, or full webhook payloads.</li>
      </ul>
      <h2>How we use it</h2>
      <p>
        Only to run Watchdog: group events into incidents, send the alerts
        you asked for by push and email, watch device health, and build
        incident reports. We do not sell personal data, and we do not use
        your video or snapshots for advertising or facial recognition.
      </p>
      <h2>Service providers</h2>
      <ul>
        <li>Render hosts the application and its PostgreSQL database.</li>
        <li>Amazon SES sends sign-in and alert email.</li>
        <li>Amazon S3 stores incident snapshot and clip files in a private bucket when object storage is enabled. Files are served only through your signed-in household session, never through public links.</li>
        <li>Ring provides device data, events, snapshots, and clips through the Ring Partner API for devices you share.</li>
        <li>Your browser vendor push service delivers web push notifications if you enable them. Push payloads contain alert text only, no Ring identifiers or media.</li>
        <li>Kit collects founding list signups on its own page under its own policy.</li>
        <li>Ring handles Watchdog subscription billing, taxes, refunds, and cancellation through Ring billing. Watchdog does not receive or store your payment card details.</li>
      </ul>
      <h2>Retention</h2>
      <ul>
        <li>Incident snapshot and clip files are deleted after 90 days by default. The incident timeline record remains.</li>
        <li>Sign-in codes and links expire in 15 minutes and work once. Only hashes are stored.</li>
        <li>Sessions are server-side, revocable, and stored only as hashes.</li>
        <li>Unlinking your Ring account deletes the stored Ring tokens and stops polling and event processing for that link.</li>
      </ul>
      <h2>Your choices</h2>
      <ul>
        <li>Download any incident report package from the Incident Vault while signed in.</li>
        <li>Download all of your household data as one ZIP file from Settings, under Your data. The export includes account details, devices, alerts, incident timelines, health history, notification settings, and Vault snapshots and clips. It never includes Ring tokens, sign-in secrets, or push keys.</li>
        <li>Unlink Ring at any time in Settings, or remove the integration in Ring, which also deletes our stored tokens.</li>
        <li>Turn off push, email, per-device alerts, or use snooze and quiet hours in Settings.</li>
        <li>Invite a family member or caregiver in Settings only if you choose to. They get view only access to exactly what you select, alerts, device health, Incident Vault, or alert delivery, they need no Ring account, and you can revoke access at any time with immediate effect. Invite, acceptance, permission, and revoke events are recorded in your sharing history. Watchdog does not use facial recognition.</li>
        <li>Delete your account yourself in Settings, under Your data. Deletion requires typing DELETE and entering a code emailed to the account address, and it permanently removes your account, household, devices, alerts, health history, notification settings, phone alert subscriptions, stored Ring tokens, and Vault reports and media. A minimal non-identifying record that a deletion happened, with rough counts and no email or identifiers, is kept. Also remove the Watchdog integration in Ring so Ring stops sharing device data. If you cannot sign in, email <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a> from the account address for help.</li>
      </ul>
      <h2>Security</h2>
      <p>
        Traffic is HTTPS. Ring webhooks are verified by HMAC signature.
        Ring tokens are encrypted at rest, sign-in and session tokens are
        stored only as hashes, and media downloads require your signed-in
        household session. There are no public share links for incident media.
      </p>
      <h2>Contact</h2>
      <p>
        Questions about this policy: <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>.
        If this policy changes, the effective date above changes with it.
      </p>
    </LegalPage>
  )
}

export function TermsPage() {
  return (
    <LegalPage title="Terms of Service">
      <p>
        Watchdog is an independent project and is not endorsed by Ring.
        By using Watchdog you agree to these terms.
      </p>
      <h2>The service</h2>
      <p>
        Watchdog receives events from Ring devices you choose to share,
        groups them into incident alerts, monitors device health, and stores
        incident reports. Watchdog depends on Ring, your devices, your
        network, and notification services, so alerts can be delayed or
        missed. Watchdog is not a monitored alarm service and does not
        contact emergency services.
      </p>
      <h2>Your account</h2>
      <ul>
        <li>Sign-in is passwordless by email code or link. Keep access to your email account secure, anyone with it can sign in as you.</li>
        <li>Only link Ring devices you own or are authorized to monitor, and tell people in your household that alerts and incident reports are being recorded.</li>
        <li>Do not use Watchdog to stalk, harass, or covertly surveil another person.</li>
        <li>Caregiver sharing is owner controlled and view only. Only invite people you trust, tell your household who has access, and revoke access when it is no longer needed.</li>
      </ul>
      <h2>Plans and payment</h2>
      <p>
        Watchdog launch pricing is $0.99 per device per month through
        Ring billing, with a 3 day free trial. The trial converts to a paid
        subscription automatically unless you cancel before the trial ends.
        Sensors are free add ons. Ring bills you, collects applicable
        taxes, and handles refunds and cancellation through Ring. You also
        need an eligible Ring plan for the devices you share with Watchdog.
        No charge or deposit is made for joining the founding list.
      </p>
      <h2>Acceptable use</h2>
      <ul>
        <li>Do not attempt to access another household data, probe or overload the service, or circumvent security controls.</li>
        <li>Do not resell or redistribute incident media of other people.</li>
      </ul>
      <h2>Availability and liability</h2>
      <p>
        The service is provided as is during development and launch.
        To the extent the law allows, Watchdog is not liable for missed or
        delayed alerts, device failures, or losses from relying on the
        service as your only security measure.
      </p>
      <h2>Incident media retention</h2>
      <p>
        Incident snapshot and clip files are deleted after 90 days by
        default. The incident timeline record remains after the media files
        are gone. Download any incident report or clip you want to keep
        before the 90 days run out, deleted media cannot be recovered.
      </p>
      <h2>Ending use</h2>
      <p>
        You can unlink Ring, export your data, delete your account in
        Settings, and stop using Watchdog at any time. Account deletion is
        permanent and cannot be undone. We may suspend accounts that abuse
        the service or violate these terms. Data handling after unlinking
        and deletion is described in the{' '}
        <a href="/privacy">Privacy Policy</a>.
      </p>
      <h2>Contact</h2>
      <p>
        Questions: <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>.
      </p>
    </LegalPage>
  )
}

export function SupportPage() {
  return (
    <PublicShell>
      <article className="wd-card wd-legal">
        <h1>Support</h1>
        <p>
          Email <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a> and
          include the email you sign in with and what you expected to happen.
          Never send your Ring password, sign-in code, or tokens. Watchdog
          will never ask for them.
        </p>
        <h2>Common fixes</h2>
        <ul>
          <li><strong>No phone alerts on iPhone:</strong> add Watchdog to the Home Screen first, open it from there, sign in with the emailed code, then enable phone alerts.</li>
          <li><strong>Empty dashboard:</strong> you may be signed in with a different email than the one you linked Ring with. Sign out and use the same email every time. Accounts are never merged automatically.</li>
          <li><strong>Too many alerts:</strong> use Silence alerts on Home, per-device mute, or quiet hours in Settings. Events still record in the Vault.</li>
          <li><strong>Sensor incident has no photo:</strong> contact sensors have no camera. Media attaches when a camera or doorbell is part of the same incident.</li>
          <li><strong>Ring device missing:</strong> only devices you shared during linking and covered by your Ring plan appear. Use Refresh devices in Settings after changing sharing in Ring.</li>
          <li><strong>Camera battery shows not reported:</strong> Ring does not share camera or doorbell battery level or signal strength with Watchdog. That is a Ring limit, not a setup error. Watchdog still alerts when the camera goes offline and when it comes back, with how long it was offline. For low battery warnings, turn on low battery alerts in the Ring app. Sensor battery and signal do show in Watchdog where Ring reports them.</li>
          <li><strong>Billing or cancellation:</strong> Watchdog is $0.99 per device per month through Ring billing after a 3 day free trial that converts to paid unless cancelled before the trial ends. Sensors are free add ons. Manage billing, refunds, and cancellation through Ring. An eligible Ring plan is required for shared devices.</li>
          <li><strong>Old clip missing:</strong> incident snapshot and clip files are deleted after 90 days by default, the timeline record remains. Download reports you want to keep before then.</li>
          <li><strong>Unlink:</strong> Settings in Watchdog, or remove the integration in Ring. Either way our stored Ring tokens are deleted.</li>
        </ul>
        <h2>Data requests</h2>
        <p>
          Export or delete your data yourself in Settings, under Your data:
          download the full account ZIP, or delete the account with the
          typed DELETE confirmation and the code emailed to you. Deletion is
          permanent, so download your data first if you want to keep it, and
          also remove the Watchdog integration in Ring. Incident reports can
          be downloaded any time from the Incident Vault. If you cannot sign
          in, email <a href={`mailto:${SUPPORT_EMAIL}`}>{SUPPORT_EMAIL}</a>{' '}
          from the address on the account.
        </p>
      </article>
    </PublicShell>
  )
}

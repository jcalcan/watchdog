import { useCallback, useEffect, useState } from 'react'
import {
  currentPushState,
  enablePush,
  isAndroid,
  isIos,
  isStandalone,
  type PushState,
} from '../push'
import {
  fetchOnboardingStatus,
  isSessionExpired,
  sendTestPush,
  type OnboardingStatus,
} from '../api/watchdog'

interface OnboardingChecklistProps {
  onSessionExpired: () => void
  onSignOut: () => void
}

interface InstallPromptEvent extends Event {
  prompt: () => Promise<void>
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>
}

/** sessionStorage flag set when a Ring claim arrived while signed out. */
export const PENDING_CLAIM_KEY = 'wd-pending-ring-claim'

/**
 * Guided setup checklist, shown until every step is honestly complete:
 * Ring linked, devices discovered, phone alerts enabled, test alert sent.
 * State comes from GET /api/onboarding/status (derived from real rows), so
 * progress survives reloads and devices. The next incomplete step gets the
 * single primary action; platform plumbing (iOS Home Screen install,
 * Android/desktop install prompt) is explained only when it is required.
 */
export function OnboardingChecklist({ onSessionExpired, onSignOut }: OnboardingChecklistProps) {
  const [status, setStatus] = useState<OnboardingStatus | null>(null)
  const [loadFailed, setLoadFailed] = useState(false)
  const [pushState, setPushState] = useState<PushState | 'loading'>('loading')
  const [installPrompt, setInstallPrompt] = useState<InstallPromptEvent | null>(null)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const refresh = useCallback(async () => {
    try {
      setStatus(await fetchOnboardingStatus())
      setLoadFailed(false)
    } catch (err: unknown) {
      if (isSessionExpired(err)) onSessionExpired()
      else setLoadFailed(true)
    }
    currentPushState().then(setPushState).catch(() => setPushState('unconfigured'))
  }, [onSessionExpired])

  useEffect(() => {
    void refresh()
    const handler = (e: Event) => {
      e.preventDefault()
      setInstallPrompt(e as InstallPromptEvent)
    }
    window.addEventListener('beforeinstallprompt', handler)
    return () => window.removeEventListener('beforeinstallprompt', handler)
  }, [refresh])

  // Hide quietly when status cannot load or setup is fully complete; the
  // dashboard itself remains the product surface after onboarding.
  if (loadFailed || status == null || (status.complete && message == null)) return null

  const pendingClaim =
    typeof sessionStorage !== 'undefined' && sessionStorage.getItem(PENDING_CLAIM_KEY) === '1'
  const wrongHouseholdGuard = !status.ringLinked && status.deviceCount === 0

  async function handleEnablePhoneAlerts() {
    setBusy(true)
    setError(null)
    setMessage(null)
    try {
      // Android/desktop: offer install first when the browser allows it,
      // then enable alerts in the same tap flow. Declining install still
      // enables alerts in the browser.
      if (installPrompt && !isStandalone()) {
        await installPrompt.prompt()
        await installPrompt.userChoice.catch(() => undefined)
        setInstallPrompt(null)
      }
      const next = await enablePush()
      setPushState(next)
      if (next === 'subscribed') {
        setMessage('Phone alerts are on for this device. Send a test alert to confirm, then tell us how setup felt in Settings, Beta feedback.')
      }
      await refresh()
    } catch (err: unknown) {
      if (isSessionExpired(err)) onSessionExpired()
      else setError(err instanceof Error ? err.message : 'Could not enable phone alerts.')
    } finally {
      setBusy(false)
    }
  }

  async function handleTestAlert() {
    setBusy(true)
    setError(null)
    setMessage(null)
    try {
      const result = await sendTestPush()
      if (result.sent > 0) {
        setMessage(
          result.sent === 1
            ? 'Test alert sent to 1 device. Check your phone.'
            : `Test alert sent to ${result.sent} devices. Check your phone.`,
        )
      } else if (result.pending > 0) {
        setMessage('Test alert is queued and will retry. Delivery is not confirmed yet.')
      } else {
        setError('Test alert could not be delivered. Re-enable phone alerts on this device, then retry.')
      }
      await refresh()
    } catch (err: unknown) {
      if (isSessionExpired(err)) onSessionExpired()
      else setError(err instanceof Error ? err.message : 'Could not send the test alert.')
    } finally {
      setBusy(false)
    }
  }

  const steps: { label: string; done: boolean; detail: string }[] = [
    {
      label: 'Connect your Ring account',
      done: status.ringLinked,
      detail: status.ringLinked
        ? 'Connected.'
        : status.linkState === 'needs_relink'
          ? 'Connection needs to be renewed from the Ring app.'
          : 'First finish the Ring test link, Log in with Ring with this same email. Then Ring app, Ring Appstore, Watchdog, share a few plan covered devices. Not visible means the test link step is not done for that account.',
    },
    {
      label: 'Find your devices',
      done: status.devicesDiscovered,
      detail: status.devicesDiscovered
        ? `${status.deviceCount} device${status.deviceCount === 1 ? '' : 's'} found.`
        : 'Devices appear here automatically after linking.',
    },
    {
      label: 'Enable phone alerts',
      done: status.phoneAlertsEnabled,
      detail: status.phoneAlertsEnabled
        ? 'On for at least one device.'
        : 'One tap on this device. Email stays as backup.',
    },
    {
      label: 'Send a test alert',
      done: status.testAlertSent,
      detail: status.testAlertSent
        ? 'Test alert delivered.'
        : 'Confirm alerts reach your phone before a real incident.',
    },
  ]
  const nextStep = steps.findIndex((s) => !s.done)

  return (
    <section className="wd-card wd-onboarding" aria-label="Setup checklist">
      <div className="wd-card-head">
        <h2>Finish setup</h2>
      </div>
      <ol className="wd-onboarding-steps">
        {steps.map((step, i) => (
          <li key={step.label} className={step.done ? 'is-done' : i === nextStep ? 'is-next' : ''}>
            <span className="wd-onboarding-mark" aria-hidden="true">{step.done ? '✓' : i + 1}</span>
            <span>
              <strong>{step.label}</strong>
              <span className="wd-state-sub"> {step.detail}</span>
            </span>
          </li>
        ))}
      </ol>

      {wrongHouseholdGuard ? (
        <div className="wd-onboarding-guard" role="status">
          <p className="wd-state-sub">
            {(pendingClaim
              ? 'You started connecting Ring, but this signed-in account has no Ring link yet. '
              : 'This account has no Ring link or devices yet. ')
              + 'If you already linked Ring, you may be signed in with a different email '
              + 'than the one you linked with. Sign out and sign back in with that email. '
              + 'Watchdog never merges accounts automatically.'}
          </p>
          <button type="button" className="wd-btn" onClick={onSignOut}>
            Sign out and use a different email
          </button>
        </div>
      ) : null}

      {nextStep === 2 ? (
        pushState === 'ios-install' || (isIos() && !isStandalone()) ? (
          <p className="wd-state-sub" role="status">
            On iPhone or iPad, use Safari, not Chrome: tap Share, then Add to
            Home Screen, open Watchdog from your Home Screen, sign in with
            the same email and code from your email if asked, then tap Enable
            phone alerts. Do not delete the Home Screen icon later, alerts
            are tied to it.
          </p>
        ) : pushState === 'denied' ? (
          <p className="wd-state-sub" role="status">
            Notifications are blocked for this site in your browser settings.
            Allow them, then tap Enable phone alerts.
          </p>
        ) : pushState === 'unsupported' ? (
          <p className="wd-state-sub" role="status">
            This browser does not support phone alerts. Open Watchdog in Chrome
            on Android, or add it to your Home Screen on iPhone. Email alerts
            still work.
          </p>
        ) : pushState === 'unconfigured' ? (
          <p className="wd-state-sub" role="status">
            Phone alerts are not configured on the server yet. Email alerts still work.
          </p>
        ) : (
          <>
          <button
            type="button"
            className="wd-btn wd-btn-primary"
            disabled={busy || pushState === 'loading'}
            onClick={handleEnablePhoneAlerts}
          >
            {busy
              ? 'Working…'
              : installPrompt && !isStandalone()
                ? isAndroid()
                  ? 'Install and enable phone alerts'
                  : 'Install Watchdog and enable phone alerts'
                : 'Enable phone alerts'}
          </button>
          {isAndroid() && !installPrompt && !isStandalone() ? (
            <p className="wd-state-sub" role="status">
              No install prompt? You can enable alerts now, then install from
              Chrome menu, Install app or Add to Home screen, and sign in
              with the same email and code if asked.
            </p>
          ) : null}
          </>
        )
      ) : null}

      {nextStep === 3 ? (
        <button
          type="button"
          className="wd-btn wd-btn-primary"
          disabled={busy}
          onClick={handleTestAlert}
        >
          {busy ? 'Sending…' : 'Send test alert'}
        </button>
      ) : null}

      {message ? <p className="wd-state wd-refresh-note" role="status">{message}</p> : null}
      {error ? <p className="wd-state wd-state-error" role="alert">{error}</p> : null}
    </section>
  )
}

export default OnboardingChecklist

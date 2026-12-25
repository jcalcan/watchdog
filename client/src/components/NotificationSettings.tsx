import { useEffect, useState } from 'react'
import { currentPushState, disablePush, enablePush, type PushState } from '../push'
import {
  fetchNotificationPreferences,
  isSessionExpired,
  saveNotificationPreferences,
  sendTestPush,
  type Device,
  type NotificationPreferences,
} from '../api/watchdog'

interface NotificationSettingsProps {
  /** Devices to offer per-device mute toggles (from the loaded device list). */
  devices: Device[]
  onSessionExpired: () => void
}

/** Event types a household can choose to be notified about. */
const EVENT_TYPES: { value: string; label: string }[] = [
  { value: 'motion_detected', label: 'Motion' },
  { value: 'button_press', label: 'Doorbell press' },
  { value: 'contact_sensor_faulted', label: 'Contact opened' },
  { value: 'contact_sensor_cleared', label: 'Contact closed' },
]

/**
 * Settings card for household notification preferences: email alerts on/off,
 * quiet hours (start/end + timezone), notifiable event types, and per-device
 * mute. Loads current settings, saves on submit, and surfaces loading / error /
 * saved states using the shared design system.
 */
export function NotificationSettings({ devices, onSessionExpired }: NotificationSettingsProps) {
  const [prefs, setPrefs] = useState<NotificationPreferences | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [saved, setSaved] = useState(false)
  const [pushState, setPushState] = useState<PushState | 'loading'>('loading')
  const [pushBusy, setPushBusy] = useState(false)
  const [installPrompt, setInstallPrompt] = useState<{ prompt: () => Promise<void> } | null>(null)
  const [testBusy, setTestBusy] = useState(false)
  const [testMessage, setTestMessage] = useState<string | null>(null)

  useEffect(() => {
    currentPushState().then(setPushState).catch(() => setPushState('unconfigured'))
    const handler = (e: Event) => {
      e.preventDefault()
      setInstallPrompt(e as unknown as { prompt: () => Promise<void> })
    }
    window.addEventListener('beforeinstallprompt', handler)
    return () => window.removeEventListener('beforeinstallprompt', handler)
  }, [])

  async function handlePushToggle() {
    setPushBusy(true)
    setError(null)
    try {
      setPushState(pushState === 'subscribed' ? await disablePush() : await enablePush())
    } catch (err: unknown) {
      if (isSessionExpired(err)) { onSessionExpired(); return }
      setError(err instanceof Error ? err.message : 'Could not change phone alerts.')
    } finally {
      setPushBusy(false)
    }
  }

  async function handleTestAlert() {
    setTestBusy(true)
    setTestMessage(null)
    setError(null)
    try {
      const result = await sendTestPush()
      setTestMessage(
        result.sent > 0
          ? `Test alert sent to ${result.sent} device${result.sent === 1 ? '' : 's'}.`
          : result.pending > 0
            ? 'Test alert queued, delivery not confirmed yet.'
            : 'Test alert could not be delivered.',
      )
    } catch (err: unknown) {
      if (isSessionExpired(err)) { onSessionExpired(); return }
      setError(err instanceof Error ? err.message : 'Could not send the test alert.')
    } finally {
      setTestBusy(false)
    }
  }

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    setError(null)
    fetchNotificationPreferences(controller.signal)
      .then((p) => {
        if (controller.signal.aborted) return
        setPrefs(p)
        setLoading(false)
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) return
        if (isSessionExpired(err)) {
          onSessionExpired()
          return
        }
        setError(err instanceof Error ? err.message : 'Failed to load settings.')
        setLoading(false)
      })
    return () => controller.abort()
  }, [onSessionExpired])

  function update(patch: Partial<NotificationPreferences>) {
    setPrefs((p) => (p ? { ...p, ...patch } : p))
    setSaved(false)
  }

  function toggleEventType(value: string) {
    if (!prefs) return
    const has = prefs.minEventTypes.includes(value)
    update({
      minEventTypes: has
        ? prefs.minEventTypes.filter((t) => t !== value)
        : [...prefs.minEventTypes, value],
    })
  }

  function toggleMute(deviceId: string) {
    if (!prefs) return
    const has = prefs.mutedDeviceIds.includes(deviceId)
    update({
      mutedDeviceIds: has
        ? prefs.mutedDeviceIds.filter((d) => d !== deviceId)
        : [...prefs.mutedDeviceIds, deviceId],
    })
  }

  async function handleSave(event: React.FormEvent) {
    event.preventDefault()
    if (!prefs) return
    setSaving(true)
    setError(null)
    setSaved(false)
    try {
      const result = await saveNotificationPreferences(prefs)
      setPrefs(result)
      setSaved(true)
    } catch (err: unknown) {
      if (isSessionExpired(err)) {
        onSessionExpired()
        return
      }
      setError(err instanceof Error ? err.message : 'Could not save settings.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <section className="wd-card wd-settings" aria-label="Notification settings">
      <div className="wd-card-head">
        <h2>Notifications</h2>
      </div>

      {loading ? (
        <p className="wd-state wd-state-loading">Loading settings…</p>
      ) : !prefs ? (
        <p className="wd-state wd-state-error" role="alert">
          Could not load settings{error ? `: ${error}` : '.'}
        </p>
      ) : (
        <form className="wd-settings-form" onSubmit={handleSave}>
          <label className="wd-toggle-row">
            <input
              type="checkbox"
              checked={prefs.emailAlertsEnabled}
              onChange={(e) => update({ emailAlertsEnabled: e.target.checked })}
            />
            <span>Email me one summary per incident</span>
          </label>

          <label className="wd-toggle-row">
            <input
              type="checkbox"
              checked={prefs.pushAlertsEnabled}
              onChange={(e) => update({ pushAlertsEnabled: e.target.checked })}
            />
            <span>Phone alerts (web push) for incidents and health</span>
          </label>

          <fieldset className="wd-settings-group">
            <legend>Phone alerts on this device</legend>
            {pushState === 'loading' ? (
              <p className="wd-state-sub">Checking phone alert support…</p>
            ) : pushState === 'unconfigured' ? (
              <p className="wd-state-sub">
                Phone alerts are not configured on the server yet. Email alerts still work.
              </p>
            ) : pushState === 'ios-install' ? (
              <p className="wd-state-sub">
                On iPhone or iPad, add Watchdog to your Home Screen first (Share, then
                Add to Home Screen), open it from there, then enable phone alerts.
              </p>
            ) : pushState === 'unsupported' ? (
              <p className="wd-state-sub">This browser does not support web push notifications.</p>
            ) : pushState === 'denied' ? (
              <p className="wd-state-sub">
                Notifications are blocked for this site in your browser settings. Allow them, then retry.
              </p>
            ) : (
              <div className="wd-push-row">
                <span className="wd-state-sub">
                  {pushState === 'subscribed'
                    ? 'Phone alerts are on for this device.'
                    : 'Get one phone alert per incident instead of repeated Ring alerts.'}
                </span>
                <button
                  type="button"
                  className="wd-btn wd-btn-primary"
                  disabled={pushBusy}
                  onClick={handlePushToggle}
                >
                  {pushBusy ? 'Working…' : pushState === 'subscribed' ? 'Turn off on this device' : 'Enable phone alerts'}
                </button>
                {pushState === 'subscribed' ? (
                  <button
                    type="button"
                    className="wd-btn"
                    disabled={testBusy}
                    onClick={handleTestAlert}
                  >
                    {testBusy ? 'Sending…' : 'Send test alert'}
                  </button>
                ) : null}
                {installPrompt ? (
                  <button
                    type="button"
                    className="wd-btn"
                    onClick={() => { void installPrompt.prompt() }}
                  >
                    Install Watchdog app
                  </button>
                ) : null}
              </div>
            )}
          </fieldset>

          <fieldset className="wd-settings-group">
            <legend>Health alerts</legend>
            <div className="wd-checks">
              <label className="wd-toggle-row">
                <input type="checkbox" checked={prefs.deviceOfflineAlertsEnabled}
                  onChange={(e) => update({ deviceOfflineAlertsEnabled: e.target.checked })} />
                <span>Device offline</span>
              </label>
              <label className="wd-toggle-row">
                <input type="checkbox" checked={prefs.poorSignalAlertsEnabled}
                  onChange={(e) => update({ poorSignalAlertsEnabled: e.target.checked })} />
                <span>Poor signal</span>
              </label>
              <label className="wd-field">
                <span>Low battery threshold %</span>
                <input type="number" min={1} max={100} placeholder="20"
                  value={prefs.lowBatteryThreshold ?? ''}
                  onChange={(e) => update({ lowBatteryThreshold: e.target.value ? Number(e.target.value) : null })} />
              </label>
              <label className="wd-field">
                <span>Reminder interval minutes</span>
                <input type="number" min={0} placeholder="Off"
                  value={prefs.reminderIntervalMinutes ?? ''}
                  onChange={(e) => update({ reminderIntervalMinutes: e.target.value ? Number(e.target.value) : null })} />
              </label>
            </div>
            <p className="wd-state-sub">
              Quiet hours and muted devices silence delivery, but health conditions still
              show on the dashboard.
            </p>
          </fieldset>

          <fieldset className="wd-settings-group">
            <legend>Quiet hours</legend>
            <div className="wd-quiet-row">
              <label className="wd-field">
                <span>Start</span>
                <input
                  type="text"
                  inputMode="numeric"
                  placeholder="22:00"
                  value={prefs.quietHoursStart ?? ''}
                  onChange={(e) => update({ quietHoursStart: e.target.value || null })}
                />
              </label>
              <label className="wd-field">
                <span>End</span>
                <input
                  type="text"
                  inputMode="numeric"
                  placeholder="07:00"
                  value={prefs.quietHoursEnd ?? ''}
                  onChange={(e) => update({ quietHoursEnd: e.target.value || null })}
                />
              </label>
              <label className="wd-field">
                <span>Timezone</span>
                <input
                  type="text"
                  placeholder="America/Chicago"
                  value={prefs.quietHoursTimeZone ?? ''}
                  onChange={(e) => update({ quietHoursTimeZone: e.target.value || null })}
                />
              </label>
            </div>
            <p className="wd-state-sub">
              During quiet hours, incidents are recorded but no email or phone alert is sent.
            </p>
          </fieldset>

          <fieldset className="wd-settings-group">
            <legend>Notify me about</legend>
            <p className="wd-state-sub">Leave all unchecked to be notified about every event.</p>
            <div className="wd-checks">
              {EVENT_TYPES.map((t) => (
                <label key={t.value} className="wd-toggle-row">
                  <input
                    type="checkbox"
                    checked={prefs.minEventTypes.includes(t.value)}
                    onChange={() => toggleEventType(t.value)}
                  />
                  <span>{t.label}</span>
                </label>
              ))}
            </div>
          </fieldset>

          {devices.length > 0 ? (
            <fieldset className="wd-settings-group">
              <legend>Muted devices</legend>
              <p className="wd-state-sub">Muted devices never trigger a notification.</p>
              <div className="wd-checks">
                {devices.map((d) => (
                  <label key={d.id} className="wd-toggle-row">
                    <input
                      type="checkbox"
                      checked={prefs.mutedDeviceIds.includes(d.id)}
                      onChange={() => toggleMute(d.id)}
                    />
                    <span>{d.name}</span>
                  </label>
                ))}
              </div>
            </fieldset>
          ) : null}

          {testMessage ? (
            <p className="wd-state wd-refresh-note" role="status">{testMessage}</p>
          ) : null}
          {error ? (
            <p className="wd-state wd-state-error" role="alert">
              {error}
            </p>
          ) : null}
          {saved ? (
            <p className="wd-state wd-refresh-note" role="status">
              Settings saved.
            </p>
          ) : null}

          <div>
            <button type="submit" className="wd-btn wd-btn-primary" disabled={saving} aria-busy={saving}>
              {saving ? 'Saving…' : 'Save settings'}
            </button>
          </div>
        </form>
      )}
    </section>
  )
}

export default NotificationSettings

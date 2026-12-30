import { useCallback, useEffect, useState, type FormEvent } from 'react'
import {
  createCaregiverInvite,
  fetchCaregiverSharing,
  fetchHouseholds,
  isSessionExpired,
  revokeCaregiverAccess,
  revokeCaregiverInvite,
  switchHousehold,
  updateCaregiverPermissions,
  type CaregiverPermissions,
  type CaregiverSharing,
  type HouseholdAccess,
} from '../api/watchdog'

interface Props {
  role: 'owner' | 'caregiver'
  onSessionExpired: () => void
}

const PERMISSION_LABELS: { key: keyof CaregiverPermissions; label: string }[] = [
  { key: 'canViewAlerts', label: 'View alerts' },
  { key: 'canViewHealth', label: 'View device health' },
  { key: 'canViewVault', label: 'View Incident Vault photos and clips' },
  { key: 'canReceiveAlerts', label: 'Receive alert emails and phone alerts' },
]

/**
 * Caregiver sharing. Owner invites family or a caregiver by email, chooses
 * exactly what they can view, and can revoke anytime with immediate effect.
 * Caregivers sign in with their own Watchdog account, no Ring account, and
 * are view only. Household switcher shows for anyone with shared access.
 */
export function CaregiverPanel({ role, onSessionExpired }: Props) {
  const [sharing, setSharing] = useState<CaregiverSharing | null>(null)
  const [households, setHouseholds] = useState<HouseholdAccess[]>([])
  const [email, setEmail] = useState('')
  const [permissions, setPermissions] = useState<CaregiverPermissions>({
    canViewAlerts: true,
    canViewHealth: true,
    canViewVault: false,
    canReceiveAlerts: false,
  })
  const [createdLink, setCreatedLink] = useState<string | null>(null)
  const [createdNotice, setCreatedNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    const homes = await fetchHouseholds()
    setHouseholds(homes)
    if (role === 'owner') setSharing(await fetchCaregiverSharing())
  }, [role])

  useEffect(() => {
    const controller = new AbortController()
    load().catch((err: unknown) => {
      if (!controller.signal.aborted && isSessionExpired(err)) onSessionExpired()
    })
    return () => controller.abort()
  }, [load, onSessionExpired])

  async function run(action: () => Promise<void>) {
    setError(null)
    try {
      await action()
      await load()
    } catch (err) {
      if (isSessionExpired(err)) onSessionExpired()
      else setError(err instanceof Error ? err.message : 'Something went wrong.')
    }
  }

  async function handleInvite(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setCreatedLink(null)
    setCreatedNotice(null)
    await run(async () => {
      const created = await createCaregiverInvite(email.trim(), permissions)
      setCreatedLink(`${window.location.origin}${created.invitePath}`)
      setCreatedNotice(
        created.emailSent
          ? `Invite email sent to ${email.trim()}. Backup link shown once:`
          : (created.emailWarning ?? 'Invite created. Send this link yourself:'),
      )
      setEmail('')
    })
  }

  return (
    <section className="wd-card" aria-label="Caregiver sharing">
      <div className="wd-card-head">
        <h2>Family and caregiver sharing</h2>
      </div>

      {households.length > 1 ? (
        <div className="wd-field">
          <span>Household you are viewing</span>
          {households.map((h) => (
            <button
              key={h.householdId}
              type="button"
              className="wd-btn wd-btn-secondary"
              disabled={h.current}
              onClick={() =>
                void run(async () => {
                  await switchHousehold(h.householdId)
                  window.location.reload()
                })
              }
            >
              {h.role === 'owner' ? 'My home' : `Shared by ${h.ownerEmail}`}
              {h.current ? ' (current)' : ''}
            </button>
          ))}
        </div>
      ) : null}

      {role === 'caregiver' ? (
        <p className="wd-state-sub">
          You have view only caregiver access to this home. The owner controls
          what you can see and can remove access at any time. You do not need a
          Ring account.
        </p>
      ) : (
        <>
          <p className="wd-state-sub">
            Invite a family member or caregiver by email. They sign in with
            their own Watchdog account, no Ring account needed, and only see
            what you choose below. They cannot change settings, snooze alerts,
            or delete anything. You can revoke access at any time and it takes
            effect immediately. Invites work once, only for that email, and
            expire in 14 days.
          </p>

          {error ? <p className="wd-state" role="alert">{error}</p> : null}
          {createdLink ? (
            <p className="wd-state" role="status">
              {createdNotice ?? 'Invite link shown once:'}{' '}
              <a href={createdLink}>{createdLink}</a>
            </p>
          ) : null}

          <form className="wd-form" onSubmit={handleInvite}>
            <label className="wd-field">
              <span>Caregiver email</span>
              <input
                type="email"
                required
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                placeholder="daughter@example.com"
              />
            </label>
            {PERMISSION_LABELS.map(({ key, label }) => (
              <label key={key} className="wd-field">
                <span>
                  <input
                    type="checkbox"
                    checked={permissions[key]}
                    onChange={(e) =>
                      setPermissions((p) => ({ ...p, [key]: e.target.checked }))
                    }
                  />{' '}
                  {label}
                </span>
              </label>
            ))}
            <button type="submit" className="wd-btn">
              Create caregiver invite
            </button>
          </form>

          {sharing?.caregivers.filter((c) => !c.revokedAt).map((c) => (
            <div key={c.memberId} className="wd-field">
              <span>{c.email} (caregiver since {new Date(c.since).toLocaleDateString()})</span>
              {PERMISSION_LABELS.map(({ key, label }) => (
                <label key={key}>
                  <input
                    type="checkbox"
                    checked={c.permissions[key]}
                    onChange={(e) =>
                      void run(() =>
                        updateCaregiverPermissions(c.memberId, {
                          ...c.permissions,
                          [key]: e.target.checked,
                        }),
                      )
                    }
                  />{' '}
                  {label}
                </label>
              ))}
              <button
                type="button"
                className="wd-btn wd-btn-secondary"
                onClick={() => void run(() => revokeCaregiverAccess(c.memberId))}
              >
                Revoke access now
              </button>
            </div>
          ))}

          {sharing?.invites.filter((i) => i.status === 'pending').map((i) => (
            <p key={i.id} className="wd-state-sub">
              Invite pending for {i.email}, expires{' '}
              {new Date(i.expiresAt).toLocaleDateString()}.{' '}
              <button
                type="button"
                className="wd-btn wd-btn-secondary"
                onClick={() => void run(() => revokeCaregiverInvite(i.id))}
              >
                Revoke invite
              </button>
            </p>
          ))}

          {sharing && sharing.audit.length > 0 ? (
            <details>
              <summary>Sharing history</summary>
              <ul className="wd-state-sub">
                {sharing.audit.map((a, index) => (
                  <li key={index}>
                    {new Date(a.createdAt).toLocaleString()}: {a.action.replaceAll('_', ' ')}{' '}
                    for {a.targetEmail} by {a.actorEmail}
                  </li>
                ))}
              </ul>
            </details>
          ) : null}
        </>
      )}
    </section>
  )
}

export default CaregiverPanel

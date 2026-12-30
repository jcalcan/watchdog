import { useCallback, useEffect, useState, type FormEvent } from 'react'
import {
  createBetaInvite,
  fetchBetaFeedback,
  fetchBetaInvites,
  fetchBetaStatus,
  isSessionExpired,
  revokeBetaInvite,
  submitFeedback,
  type BetaFeedbackItem,
  type BetaInvite,
  type FeedbackCategory,
} from '../api/watchdog'

interface Props {
  onSessionExpired: () => void
}

const CATEGORIES: { value: FeedbackCategory; label: string }[] = [
  { value: 'bug', label: 'Something broke' },
  { value: 'confusing', label: 'Confusing' },
  { value: 'missing', label: 'Missing feature' },
  { value: 'praise', label: 'Working well' },
  { value: 'other', label: 'Other' },
]

/**
 * Beta feedback for every signed-in household, plus the admin invite console
 * (create/revoke invites, slot usage, feedback list and CSV export) when the
 * signed-in email is on the admin allowlist. Invite links are shown once at
 * creation; only their hash is stored server-side.
 */
export function BetaPanel({ onSessionExpired }: Props) {
  const [isAdmin, setIsAdmin] = useState(false)
  const [rating, setRating] = useState(5)
  const [category, setCategory] = useState<FeedbackCategory>('bug')
  const [message, setMessage] = useState('')
  const [feedbackState, setFeedbackState] = useState<'idle' | 'sending' | 'sent' | 'error'>('idle')

  const [invites, setInvites] = useState<BetaInvite[]>([])
  const [slots, setSlots] = useState<{ used: number; max: number } | null>(null)
  const [inviteEmail, setInviteEmail] = useState('')
  const [createdLink, setCreatedLink] = useState<string | null>(null)
  const [adminError, setAdminError] = useState<string | null>(null)
  const [feedbackRows, setFeedbackRows] = useState<BetaFeedbackItem[]>([])

  const loadAdmin = useCallback(async () => {
    const [list, rows] = await Promise.all([fetchBetaInvites(), fetchBetaFeedback()])
    setInvites(list.invites)
    setSlots({ used: list.slotsUsed, max: list.maxInvites })
    setFeedbackRows(rows)
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    fetchBetaStatus(controller.signal)
      .then(async (status) => {
        if (controller.signal.aborted) return
        setIsAdmin(status.isAdmin)
        if (status.isAdmin) await loadAdmin()
      })
      .catch((err: unknown) => {
        if (!controller.signal.aborted && isSessionExpired(err)) onSessionExpired()
      })
    return () => controller.abort()
  }, [loadAdmin, onSessionExpired])

  async function handleFeedback(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setFeedbackState('sending')
    try {
      await submitFeedback(rating, category, message)
      setMessage('')
      setFeedbackState('sent')
      if (isAdmin) await loadAdmin()
    } catch (err) {
      if (isSessionExpired(err)) onSessionExpired()
      else setFeedbackState('error')
    }
  }

  async function handleCreateInvite(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setAdminError(null)
    setCreatedLink(null)
    try {
      const created = await createBetaInvite(inviteEmail)
      setCreatedLink(`${window.location.origin}${created.invitePath}`)
      setInviteEmail('')
      await loadAdmin()
    } catch (err) {
      if (isSessionExpired(err)) onSessionExpired()
      else setAdminError(err instanceof Error ? err.message : 'Could not create invite.')
    }
  }

  async function handleRevoke(id: string) {
    setAdminError(null)
    try {
      await revokeBetaInvite(id)
      await loadAdmin()
    } catch (err) {
      if (isSessionExpired(err)) onSessionExpired()
      else setAdminError('Could not revoke that invite.')
    }
  }

  return (
    <>
      <section className="wd-card" aria-label="Beta feedback">
        <div className="wd-card-head">
          <h2>Beta feedback</h2>
        </div>
        <p className="wd-state-sub">
          Tell us what broke or confused you. Feedback is tied to your account
          email so we can follow up, and it is deleted with your account.
        </p>
        {feedbackState === 'sent' ? (
          <p className="wd-state" role="status">Thanks, feedback sent.</p>
        ) : null}
        <form className="wd-form" onSubmit={handleFeedback}>
          <label className="wd-field">
            <span>Rating</span>
            <select
              value={rating}
              onChange={(e) => setRating(Number(e.target.value))}
              aria-label="Rating"
            >
              <option value={5}>5, great</option>
              <option value={4}>4, good</option>
              <option value={3}>3, okay</option>
              <option value={2}>2, rough</option>
              <option value={1}>1, broken</option>
            </select>
          </label>
          <label className="wd-field">
            <span>Category</span>
            <select
              value={category}
              onChange={(e) => setCategory(e.target.value as FeedbackCategory)}
              aria-label="Category"
            >
              {CATEGORIES.map((c) => (
                <option key={c.value} value={c.value}>{c.label}</option>
              ))}
            </select>
          </label>
          <label className="wd-field">
            <span>Message</span>
            <textarea
              required
              maxLength={2000}
              rows={4}
              value={message}
              placeholder="What happened, and what did you expect?"
              onChange={(e) => setMessage(e.target.value)}
            />
          </label>
          {feedbackState === 'error' ? (
            <p className="wd-state wd-state-error" role="alert">
              Could not send feedback. Please try again.
            </p>
          ) : null}
          <button type="submit" className="wd-btn wd-btn-primary" disabled={feedbackState === 'sending'}>
            {feedbackState === 'sending' ? 'Sending…' : 'Send feedback'}
          </button>
        </form>
      </section>

      {isAdmin ? (
        <section className="wd-card" aria-label="Beta invites admin">
          <div className="wd-card-head">
            <h2>Beta invites</h2>
          </div>
          {slots ? (
            <p className="wd-state-sub">
              {slots.used} of {slots.max} invite slots used. Ring staging
              allows 10 test users total, so add each tester in the Ring
              Developer Portal too before they connect Ring.
            </p>
          ) : null}
          <form className="wd-form" onSubmit={handleCreateInvite}>
            <label className="wd-field">
              <span>Tester email</span>
              <input
                type="email"
                required
                value={inviteEmail}
                placeholder="tester@example.com"
                onChange={(e) => setInviteEmail(e.target.value)}
              />
            </label>
            <button type="submit" className="wd-btn wd-btn-primary">Create invite</button>
          </form>
          {adminError ? (
            <p className="wd-state wd-state-error" role="alert">{adminError}</p>
          ) : null}
          {createdLink ? (
            <p className="wd-state" role="status">
              Invite link, shown once. Send it to the tester:{' '}
              <input readOnly value={createdLink} aria-label="Invite link" onFocus={(e) => e.target.select()} />
            </p>
          ) : null}
          {invites.length === 0 ? (
            <p className="wd-state-sub">No invites yet.</p>
          ) : (
            <ul>
              {invites.map((invite) => (
                <li key={invite.id}>
                  {invite.email}, {invite.status}, expires{' '}
                  {new Date(invite.expiresAt).toLocaleDateString()}
                  {invite.status === 'pending' ? (
                    <>
                      {' '}
                      <button type="button" className="wd-btn wd-btn-secondary" onClick={() => handleRevoke(invite.id)}>
                        Revoke
                      </button>
                    </>
                  ) : null}
                </li>
              ))}
            </ul>
          )}
          <div className="wd-card-head">
            <h2>Feedback received</h2>
          </div>
          <p className="wd-state-sub">
            <a href="/api/beta/admin/feedback/export">Download feedback CSV</a>
          </p>
          {feedbackRows.length === 0 ? (
            <p className="wd-state-sub">No feedback yet.</p>
          ) : (
            <ul>
              {feedbackRows.map((row) => (
                <li key={row.id}>
                  {row.rating}/5, {row.category}, {row.email}: {row.message}
                </li>
              ))}
            </ul>
          )}
        </section>
      ) : null}
    </>
  )
}

export default BetaPanel

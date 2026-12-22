import { useState } from 'react'
import {
  deleteAccount,
  downloadAccountExport,
  InvalidDeletionConfirmationError,
  isSessionExpired,
  purgeAllVaultMedia,
  requestAccountDeletionCode,
} from '../api/watchdog'

interface Props {
  onSessionExpired: () => void
  /** Called after the server confirms deletion; App returns to sign-in. */
  onDeleted: () => void
}

type Stage = 'idle' | 'confirming' | 'purging-media'

/**
 * Settings "Your data" card: full account export download plus the danger
 * zone. Deletion is a two-step flow — request an emailed code, then type
 * DELETE and the code — with the irreversible scope spelled out before
 * anything is sent.
 */
export default function AccountDangerZone({ onSessionExpired, onDeleted }: Props) {
  const [stage, setStage] = useState<Stage>('idle')
  const [exporting, setExporting] = useState(false)
  const [sendingCode, setSendingCode] = useState(false)
  const [deleting, setDeleting] = useState(false)
  const [codeSent, setCodeSent] = useState(false)
  const [confirmation, setConfirmation] = useState('')
  const [code, setCode] = useState('')
  const [mediaConfirmation, setMediaConfirmation] = useState('')
  const [purgingMedia, setPurgingMedia] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)

  function handleError(err: unknown, fallback: string) {
    if (isSessionExpired(err)) {
      onSessionExpired()
      return
    }
    setError(err instanceof Error ? err.message : fallback)
  }

  async function handleExport() {
    setError(null)
    setNotice(null)
    setExporting(true)
    try {
      await downloadAccountExport()
      setNotice('Your account export download has started.')
    } catch (err) {
      handleError(err, 'Export failed. Try again.')
    } finally {
      setExporting(false)
    }
  }

  async function handleSendCode() {
    setError(null)
    setNotice(null)
    setSendingCode(true)
    try {
      await requestAccountDeletionCode()
      setCodeSent(true)
      setNotice('A deletion code was emailed to the account address. It expires in 15 minutes.')
    } catch (err) {
      handleError(err, 'Could not send the deletion code. Try again.')
    } finally {
      setSendingCode(false)
    }
  }

  async function handleDelete() {
    setError(null)
    setDeleting(true)
    try {
      await deleteAccount(confirmation, code)
      onDeleted()
    } catch (err) {
      if (err instanceof InvalidDeletionConfirmationError) {
        setError(err.message)
      } else {
        handleError(err, 'Account deletion failed. Nothing was deleted; try again.')
      }
      setDeleting(false)
    }
  }


  async function handlePurgeMedia() {
    setError(null)
    setNotice(null)
    setPurgingMedia(true)
    try {
      const result = await purgeAllVaultMedia(mediaConfirmation)
      setStage('idle')
      setMediaConfirmation('')
      setNotice(
        `Deleted ${result.purgedCount} Vault snapshot(s) and clip(s). ` +
          'Your account, devices, alerts, and incident timelines were kept.',
      )
    } catch (err) {
      handleError(err, 'Deleting Vault media failed. Try again.')
    } finally {
      setPurgingMedia(false)
    }
  }

  const canDelete = confirmation === 'DELETE' && code.length === 6 && !deleting

  return (
    <section className="wd-card wd-danger-zone" aria-label="Your data">
      <div className="wd-card-head">
        <h2>Your data</h2>
      </div>
      <p className="wd-danger-copy">
        Download everything Watchdog holds for your household: account details,
        devices, alerts, incident timelines, health history, notification
        settings, and Vault snapshots and clips, as one ZIP file. Ring tokens
        and sign-in secrets are never included.
      </p>
      <button
        type="button"
        className="wd-btn wd-btn-secondary"
        onClick={handleExport}
        disabled={exporting}
      >
        {exporting ? 'Preparing export…' : 'Download my data'}
      </button>

      <div className="wd-danger-divider" role="separator" />

      <h3 className="wd-danger-title">Delete all Vault media</h3>
      {stage === 'purging-media' ? (
        <div className="wd-form">
          <p className="wd-danger-copy">
            <strong>This is permanent.</strong> Every Vault snapshot and clip
            for your household will be deleted. Your account, devices,
            alerts, and incident timelines stay. New incidents will record
            fresh media.
          </p>
          <label className="wd-field">
            <span>Type DELETE MEDIA to confirm</span>
            <input
              type="text"
              value={mediaConfirmation}
              onChange={(e) => setMediaConfirmation(e.target.value)}
              autoComplete="off"
              autoCapitalize="characters"
              placeholder="DELETE MEDIA"
            />
          </label>
          <div className="wd-danger-actions">
            <button
              type="button"
              className="wd-btn wd-btn-danger"
              onClick={handlePurgeMedia}
              disabled={mediaConfirmation !== 'DELETE MEDIA' || purgingMedia}
            >
              {purgingMedia ? 'Deleting media…' : 'Delete all Vault media'}
            </button>
            <button
              type="button"
              className="wd-btn wd-btn-ghost"
              onClick={() => {
                setStage('idle')
                setMediaConfirmation('')
                setError(null)
              }}
              disabled={purgingMedia}
            >
              Cancel
            </button>
          </div>
        </div>
      ) : (
        <>
          <p className="wd-danger-copy">
            Delete every stored Vault snapshot and clip and start fresh.
            Your account, devices, alerts, and incident timelines are kept.
          </p>
          <button
            type="button"
            className="wd-btn wd-btn-danger"
            onClick={() => {
              setStage('purging-media')
              setError(null)
              setNotice(null)
            }}
          >
            Delete all Vault media…
          </button>
        </>
      )}

      <div className="wd-danger-divider" role="separator" />

      <h3 className="wd-danger-title">Delete account</h3>
      {stage === 'idle' ? (
        <>
          <p className="wd-danger-copy">
            Permanently delete your Watchdog account and household data,
            including devices, alerts, health history, and Vault reports and
            media. This cannot be undone. Download your data first if you
            want to keep it.
          </p>
          <button
            type="button"
            className="wd-btn wd-btn-danger"
            onClick={() => {
              setStage('confirming')
              setError(null)
              setNotice(null)
            }}
          >
            Delete my account…
          </button>
        </>
      ) : (
        <div className="wd-form">
          <p className="wd-danger-copy">
            <strong>This is permanent.</strong> Your account, household,
            devices, alerts, health history, notification settings, phone
            alert subscriptions, and Vault reports and media will be deleted.
            Stored Ring tokens are deleted too. Also remove the Watchdog
            integration in the Ring app or Appstore so Ring stops sharing
            device data.
          </p>
          <button
            type="button"
            className="wd-btn wd-btn-secondary"
            onClick={handleSendCode}
            disabled={sendingCode}
          >
            {sendingCode
              ? 'Sending code…'
              : codeSent
                ? 'Email me a new code'
                : 'Email me a deletion code'}
          </button>
          <label className="wd-field">
            <span>Type DELETE to confirm</span>
            <input
              type="text"
              value={confirmation}
              onChange={(e) => setConfirmation(e.target.value)}
              autoComplete="off"
              autoCapitalize="characters"
              placeholder="DELETE"
            />
          </label>
          <label className="wd-field">
            <span>6-digit code from your email</span>
            <input
              type="text"
              value={code}
              onChange={(e) => setCode(e.target.value.replace(/\D/g, '').slice(0, 6))}
              inputMode="numeric"
              autoComplete="one-time-code"
              placeholder="123456"
            />
          </label>
          <div className="wd-danger-actions">
            <button
              type="button"
              className="wd-btn wd-btn-danger"
              onClick={handleDelete}
              disabled={!canDelete}
            >
              {deleting ? 'Deleting…' : 'Permanently delete my account'}
            </button>
            <button
              type="button"
              className="wd-btn wd-btn-ghost"
              onClick={() => {
                setStage('idle')
                setConfirmation('')
                setCode('')
                setError(null)
              }}
              disabled={deleting}
            >
              Cancel
            </button>
          </div>
        </div>
      )}

      {notice ? (
        <p className="wd-refresh-note" role="status">
          {notice}
        </p>
      ) : null}
      {error ? (
        <p className="wd-state wd-state-error" role="alert">
          {error}
        </p>
      ) : null}
    </section>
  )
}

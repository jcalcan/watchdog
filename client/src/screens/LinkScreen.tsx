import { useState } from 'react'
import { LinkState, unlinkRing } from '../api/watchdog'

interface LinkScreenProps {
  /**
   * Current Ring link state.
   *
   * TODO: there is no dedicated link-state endpoint yet. GET /auth/me does not
   * surface the Ring link state. When the backend adds GET /api/ring/link-status
   * it should feed this prop (fetch on mount, map the response to a LinkState).
   * Until then the parent supplies the state locally so the four UI states can
   * be exercised and shipped.
   */
  linkState: LinkState
  /** Called after a successful unlink so the parent can refresh link state. */
  onUnlinked?: () => void
}

/**
 * R2 — Ring account Link screen. Renders the four link states:
 *   - unlinked:     no Ring account connected; show linking instructions.
 *   - awaiting:     a link was started and we are waiting for it to complete.
 *   - claimed:      connected; show "connected" plus an Unlink button.
 *   - needs_relink: the link expired/revoked; prompt the user to re-link.
 *
 * The client never sees Ring tokens or secrets — it only calls the Watchdog
 * backend endpoints.
 */
export function LinkScreen({ linkState, onUnlinked }: LinkScreenProps) {
  const [unlinking, setUnlinking] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function handleUnlink() {
    setUnlinking(true)
    setError(null)
    try {
      await unlinkRing()
      onUnlinked?.()
    } catch {
      setError('Could not unlink your Ring account. Please try again.')
    } finally {
      setUnlinking(false)
    }
  }

  return (
    <section className="wd-card wd-panel-link" aria-label="Ring account link">
      <div className="wd-card-head">
        <h2>Ring account</h2>
      </div>

      {linkState === LinkState.Unlinked ? (
        <div className="wd-link-state" data-state="unlinked">
          <p className="wd-state">No Ring account is linked yet.</p>
          {/*
            TODO: there is no /auth/ring/start redirect available in the
            one-way link flow, so we cannot offer a "start linking" link here.
            Show instructions instead. Replace with the real affordance once the
            backend exposes a start endpoint.
          */}
          <p>
            To link your Ring account, follow the linking instructions provided
            by your Watchdog administrator. Once the link completes, this screen
            will show your account as connected.
          </p>
        </div>
      ) : null}

      {linkState === LinkState.Awaiting ? (
        <div className="wd-link-state" data-state="awaiting">
          <p className="wd-state" role="status">
            Waiting for your Ring account link to complete…
          </p>
          <p>Keep this page open; the status will update when linking finishes.</p>
        </div>
      ) : null}

      {linkState === LinkState.Claimed ? (
        <div className="wd-link-state" data-state="claimed">
          <p className="wd-state wd-link-connected">
            Your Ring account is connected.
          </p>
          {error ? (
            <p className="wd-state wd-state-error" role="alert">
              {error}
            </p>
          ) : null}
          <button type="button" className="wd-btn wd-btn-secondary" onClick={handleUnlink} disabled={unlinking}>
            {unlinking ? 'Unlinking…' : 'Unlink Ring account'}
          </button>
        </div>
      ) : null}

      {linkState === LinkState.NeedsRelink ? (
        <div className="wd-link-state" data-state="needs_relink">
          <p className="wd-state wd-state-error" role="alert">
            Your Ring account link needs attention — please re-link to keep
            device monitoring working.
          </p>
          {/* Same one-way-flow limitation as the unlinked state applies here. */}
          <p>
            Follow the re-linking instructions provided by your Watchdog
            administrator to restore the connection.
          </p>
        </div>
      ) : null}
    </section>
  )
}

export default LinkScreen

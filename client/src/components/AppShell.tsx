import type { ReactNode } from 'react'
import { LinkState, type LinkState as LinkStateType } from '../api/watchdog'
import StatusPill, { type PillTone } from './StatusPill'
import Footer from './Footer'

interface AppShellProps {
  /** Ring link state for the connection indicator; null while still loading. */
  linkState: LinkStateType | null
  onSignOut: () => void
  title: string
  subtitle?: string
  children: ReactNode
}

/** Maps the Ring link state to a connection pill tone + label. */
function connection(linkState: LinkStateType | null): { tone: PillTone; label: string } {
  switch (linkState) {
    case LinkState.Claimed:
      return { tone: 'ok', label: 'Ring connected' }
    case LinkState.Awaiting:
      return { tone: 'warn', label: 'Ring linking…' }
    case LinkState.NeedsRelink:
      return { tone: 'danger', label: 'Ring needs attention' }
    case LinkState.Unlinked:
      return { tone: 'neutral', label: 'Ring not linked' }
    default:
      return { tone: 'neutral', label: 'Checking Ring…' }
  }
}

/**
 * The app chrome every authenticated screen inherits: a dark top bar with the
 * Watchdog wordmark, the Ring connection status, and sign out; a max-width main
 * content column with a page title; and the persistent footer.
 */
export function AppShell({ linkState, onSignOut, title, subtitle, children }: AppShellProps) {
  const conn = connection(linkState)
  return (
    <div className="wd-shell">
      <header className="wd-topbar">
        <div className="wd-topbar-inner">
          <div className="wd-brand">
            <span className="wd-brand-mark" aria-hidden="true">
              {/* Simple shield glyph — no stock imagery. */}
              <svg width="22" height="22" viewBox="0 0 24 24" fill="none" aria-hidden="true">
                <path
                  d="M12 2 4 5v6c0 5 3.5 8.5 8 11 4.5-2.5 8-6 8-11V5l-8-3Z"
                  fill="currentColor"
                  opacity="0.9"
                />
                <path d="m8.5 12 2.5 2.5 4.5-5" stroke="#0b1020" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
              </svg>
            </span>
            <span className="wd-brand-word">Watchdog</span>
            <span className="wd-brand-sub">for Ring</span>
          </div>
          <div className="wd-topbar-right">
            <StatusPill tone={conn.tone} dot>
              {conn.label}
            </StatusPill>
            <button type="button" className="wd-btn wd-btn-ghost wd-topbar-signout" onClick={onSignOut}>
              Sign out
            </button>
          </div>
        </div>
      </header>

      <main className="wd-content">
        <div className="wd-page-head">
          <h1>{title}</h1>
          {subtitle ? <p className="wd-page-sub">{subtitle}</p> : null}
        </div>
        {children}
      </main>

      <Footer />
    </div>
  )
}

export default AppShell

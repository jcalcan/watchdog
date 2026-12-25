import type { ReactNode } from 'react'
import { LinkState, type LinkState as LinkStateType } from '../api/watchdog'
import StatusPill, { type PillTone } from './StatusPill'
import Footer from './Footer'
import Icon, { type IconName } from './Icons'
import type { DashboardTab } from './HomeDashboard'

interface AppShellProps {
  /** Ring link state for the connection indicator; null while still loading. */
  linkState: LinkStateType | null
  onSignOut: () => void
  title: string
  subtitle?: string
  /** Active dashboard tab; when set, tab navigation is shown. */
  tab?: DashboardTab
  onTabChange?: (tab: DashboardTab) => void
  children: ReactNode
}

const TABS: { id: DashboardTab; label: string; icon: IconName }[] = [
  { id: 'home', label: 'Home', icon: 'home' },
  { id: 'alerts', label: 'Alerts', icon: 'bell' },
  { id: 'devices', label: 'Devices', icon: 'video' },
  { id: 'vault', label: 'Vault', icon: 'folder' },
  { id: 'settings', label: 'Settings', icon: 'settings' },
]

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
 * App chrome: light brand header, tab navigation (bottom bar on phones,
 * side rail on desktop), content column, footer. Tabs use real buttons with
 * aria-current so screen readers and keyboards get the same structure.
 */
export function AppShell({
  linkState,
  onSignOut,
  title,
  subtitle,
  tab,
  onTabChange,
  children,
}: AppShellProps) {
  const conn = connection(linkState)
  const showTabs = tab != null && onTabChange != null
  return (
    <div className={showTabs ? 'wd-shell wd-shell-tabs' : 'wd-shell'}>
      <header className="wd-topbar">
        <div className="wd-topbar-inner">
          <div className="wd-brand">
            <span className="wd-brand-mark" aria-hidden="true">
              <Icon name="shield" size={30} />
            </span>
            <span className="wd-brand-text">
              <span className="wd-brand-word">Watchdog</span>
              <span className="wd-brand-sub">for Ring</span>
            </span>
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

      <div className="wd-shell-body">
        {showTabs ? (
          <nav className="wd-tabbar" aria-label="Dashboard">
            {TABS.map((t) => (
              <button
                key={t.id}
                type="button"
                className={tab === t.id ? 'wd-tab is-active' : 'wd-tab'}
                aria-current={tab === t.id ? 'page' : undefined}
                onClick={() => onTabChange(t.id)}
              >
                <span className="wd-tab-icon">
                  <Icon name={t.icon} size={23} />
                </span>
                <span className="wd-tab-label">{t.label}</span>
              </button>
            ))}
          </nav>
        ) : null}

        <main className="wd-content">
          <div className="wd-page-head">
            <h1>{title}</h1>
            {subtitle ? <p className="wd-page-sub">{subtitle}</p> : null}
          </div>
          {children}
        </main>
      </div>

      <Footer />
    </div>
  )
}

export default AppShell

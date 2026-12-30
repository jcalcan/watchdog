import type { ReactNode } from 'react'

export type PillTone = 'ok' | 'danger' | 'warn' | 'neutral' | 'info'

interface StatusPillProps {
  tone: PillTone
  children: ReactNode
  /** Show the leading status dot (for online/offline style pills). */
  dot?: boolean
}

/**
 * A small status pill used for online state, link health, and badges. Tone maps
 * to the design-token color pairs; `dot` adds a leading status dot.
 */
export function StatusPill({ tone, children, dot = false }: StatusPillProps) {
  return (
    <span className={`wd-pill wd-pill-${tone}`}>
      {dot ? <span className="wd-pill-dot" aria-hidden="true" /> : null}
      {children}
    </span>
  )
}

export default StatusPill

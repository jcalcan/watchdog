import { useState } from 'react'
import type { Alert, AlertGroup } from '../api/watchdog'
import Icon from './Icons'

/** Threshold above which a group is collapsed by default. */
const COLLAPSE_OVER = 3

/** Human label for a Ring event type (keeps unknown types readable). */
export function eventLabel(eventType: string): string {
  switch (eventType) {
    case 'motion_detected':
      return 'Motion'
    case 'button_press':
      return 'Doorbell press'
    case 'contact_sensor_faulted':
      return 'Contact opened'
    case 'contact_sensor_cleared':
      return 'Contact closed'
    default:
      return eventType.replace(/_/g, ' ')
  }
}

/** "Motion · human" when a sub_type is present, else just the event label. */
export function alertLabel(alert: Alert): string {
  const base = eventLabel(alert.eventType)
  return alert.subType ? `${base} · ${alert.subType}` : base
}

/** Status-dot tone for an event type (doorbell/motion vs contact vs other). */
function toneFor(eventType: string): string {
  if (eventType === 'button_press') return 'wd-dot-info'
  if (eventType === 'motion_detected') return 'wd-dot-warn'
  if (eventType.startsWith('contact_sensor')) return 'wd-dot-neutral'
  return 'wd-dot-neutral'
}

/** Relative time like "3m ago" / "2h ago"; falls back to a date for old events. */
function relativeTime(iso: string, now: number): string {
  const then = new Date(iso).getTime()
  const secs = Math.max(0, Math.round((now - then) / 1000))
  if (secs < 60) return 'just now'
  const mins = Math.round(secs / 60)
  if (mins < 60) return `${mins}m ago`
  const hrs = Math.round(mins / 60)
  if (hrs < 24) return `${hrs}h ago`
  const days = Math.round(hrs / 24)
  if (days < 7) return `${days}d ago`
  return new Date(iso).toLocaleDateString()
}

interface IncidentCardProps {
  group: AlertGroup
  /** Reference "now" epoch ms for relative times (injectable for tests). */
  now?: number
  /** Opens this incident in the Vault (snapshot, clip, timeline). */
  onOpen: (groupId: string) => void
}

/**
 * One incident = one card. The header shows the newest time (relative +
 * absolute), the event count, and the distinct devices involved. Groups with
 * more than three events collapse by default and expand on demand; smaller
 * groups always show their rows. The header and every alert row are buttons
 * that open this incident directly in the Vault, no hunting for the clip.
 */
export function IncidentCard({ group, now = Date.now(), onOpen }: IncidentCardProps) {
  const many = group.alerts.length > COLLAPSE_OVER
  const [expanded, setExpanded] = useState(!many)

  const devices = [...new Set(group.alerts.map((a) => a.deviceName))]
  const devicesLabel =
    devices.length <= 2 ? devices.join(', ') : `${devices[0]} +${devices.length - 1} more`
  const lead = group.alerts[0] // newest-first within the group

  return (
    <li className="wd-incident">
      <div className="wd-incident-head">
        <button
          type="button"
          className="wd-incident-open"
          onClick={() => onOpen(group.groupId)}
          aria-label={`Open ${group.alerts.length > 1 ? `${group.alerts.length} events` : alertLabel(lead)} from ${devicesLabel}, ${relativeTime(group.latestAt, now)}, in Incident Vault`}
        >
          <span className={`wd-incident-dot ${toneFor(lead.eventType)}`} aria-hidden="true" />
          <span className="wd-incident-headings">
            <span className="wd-incident-title">
              {group.alerts.length > 1 ? `${group.alerts.length} events` : alertLabel(lead)}
            </span>
            <span className="wd-incident-meta">
              <span className="wd-incident-devices">{devicesLabel}</span>
              <span aria-hidden="true"> · </span>
              <time dateTime={group.latestAt} title={new Date(group.latestAt).toLocaleString()}>
                {relativeTime(group.latestAt, now)}
              </time>
            </span>
          </span>
          <span className="wd-incident-chevron" aria-hidden="true">
            <Icon name="chevron" size={18} />
          </span>
        </button>
        {many ? (
          <button
            type="button"
            className="wd-btn wd-btn-ghost wd-incident-toggle"
            aria-expanded={expanded}
            onClick={() => setExpanded((v) => !v)}
          >
            {expanded ? 'Collapse' : `Show ${group.alerts.length}`}
          </button>
        ) : null}
      </div>

      {expanded ? (
        <ul className="wd-incident-items">
          {group.alerts.map((alert) => (
            <li key={alert.id}>
              <button
                type="button"
                className="wd-incident-item"
                onClick={() => onOpen(group.groupId)}
                aria-label={`Open ${alertLabel(alert)} from ${alert.deviceName} in Incident Vault`}
              >
                <span className="wd-incident-device">{alert.deviceName}</span>
                <span className="wd-incident-event">{alertLabel(alert)}</span>
                <time
                  className="wd-incident-item-time"
                  dateTime={alert.createdAt}
                  title={new Date(alert.createdAt).toLocaleString()}
                >
                  {new Date(alert.createdAt).toLocaleTimeString()}
                </time>
              </button>
            </li>
          ))}
        </ul>
      ) : null}
    </li>
  )
}

export default IncidentCard

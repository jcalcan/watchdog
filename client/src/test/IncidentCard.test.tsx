import { describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen } from '@testing-library/react'
import IncidentCard from '../components/IncidentCard'
import type { Alert, AlertGroup } from '../api/watchdog'

function makeAlert(i: number, device = 'Backdoor'): Alert {
  return {
    id: `a${i}`,
    deviceName: device,
    eventType: 'motion_detected',
    subType: null,
    eventTimeUtc: '2026-12-20T00:00:00Z',
    createdAt: `2026-12-20T00:00:${String(i).padStart(2, '0')}Z`,
    groupId: 'g1',
  }
}

function group(count: number, devices?: string[]): AlertGroup {
  const alerts = Array.from({ length: count }, (_, i) =>
    makeAlert(count - i, devices ? devices[i % devices.length] : 'Backdoor'),
  )
  return { groupId: 'g1', latestAt: alerts[0].createdAt, alerts }
}

describe('IncidentCard', () => {
  it('shows all rows for a small group (<= 3 events) with no toggle', () => {
    render(<IncidentCard group={group(2)} now={Date.parse('2026-12-20T00:05:00Z')} onOpen={() => {}} />)

    // Both item rows rendered; no expand/collapse control for a small group.
    expect(screen.getAllByText('Backdoor').length).toBeGreaterThanOrEqual(2)
    expect(screen.queryByRole('button', { name: /show|collapse/i })).not.toBeInTheDocument()
  })

  it('collapses a large group (> 3 events) by default and expands on demand', () => {
    render(
      <IncidentCard
        group={group(5, ['Backdoor', 'Indoor cam', 'Driveway'])}
        now={Date.parse('2026-12-20T00:05:00Z')}
        onOpen={() => {}}
      />,
    )

    // Header shows the count and the devices involved (summarized when >2).
    expect(screen.getByText(/5 events/i)).toBeInTheDocument()
    expect(screen.getByText(/\+\d+ more/i)).toBeInTheDocument()

    // Collapsed by default: the expand control is present and not expanded, and
    // the individual item rows are not shown yet.
    const toggle = screen.getByRole('button', { name: /show 5/i })
    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(screen.queryByText('Indoor cam')).not.toBeInTheDocument()

    // Expand -> rows appear.
    fireEvent.click(toggle)
    expect(screen.getByRole('button', { name: /collapse/i })).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getAllByText('Indoor cam').length).toBeGreaterThan(0)
  })

  it('header and every row are buttons that open the incident, keyboard included', () => {
    const onOpen = vi.fn()
    render(
      <IncidentCard
        group={group(2)}
        now={Date.parse('2026-12-20T00:05:00Z')}
        onOpen={onOpen}
      />,
    )

    const header = screen.getByRole('button', { name: /open 2 events/i })
    header.focus()
    expect(header).toHaveFocus()
    fireEvent.click(header)
    expect(onOpen).toHaveBeenCalledWith('g1')

    const rows = screen.getAllByRole('button', { name: /open motion from backdoor/i })
    expect(rows).toHaveLength(2)
    fireEvent.click(rows[1])
    expect(onOpen).toHaveBeenCalledTimes(2)
  })

  it('shows a relative time in the header', () => {
    render(<IncidentCard group={group(1)} now={Date.parse('2026-12-20T00:05:00Z')} onOpen={() => {}} />)
    // latestAt is 00:00:01, now is 00:05:00 -> "5m ago".
    expect(screen.getByText(/ago/i)).toBeInTheDocument()
  })
})

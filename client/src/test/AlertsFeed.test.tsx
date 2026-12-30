import { afterEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import AlertsFeed from '../components/AlertsFeed'
import type { Alert } from '../api/watchdog'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function alert(partial: Partial<Alert> & { id: string }): Alert {
  return {
    deviceName: 'Backdoor',
    eventType: 'motion_detected',
    subType: null,
    eventTimeUtc: '2026-12-20T00:00:00Z',
    createdAt: '2026-12-20T00:00:00Z',
    groupId: 'g1',
    ...partial,
  }
}

afterEach(() => {
  vi.restoreAllMocks()
})

describe('AlertsFeed', () => {
  it('renders grouped incident cards with device names and a count when grouped', async () => {
    // Two alerts share one group id -> one card showing "2 events" and both devices.
    const alerts: Alert[] = [
      alert({ id: 'a1', groupId: 'g1', deviceName: 'Backdoor', eventType: 'motion_detected', subType: 'human', createdAt: '2026-12-20T00:00:30Z' }),
      alert({ id: 'a2', groupId: 'g1', deviceName: 'Indoor cam', eventType: 'contact_sensor_faulted', createdAt: '2026-12-20T00:00:00Z' }),
    ]
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ alerts, nextCursor: null })) as unknown as typeof fetch

    render(<AlertsFeed onSessionExpired={() => {}} onOpenIncident={() => {}} />)

    // One grouped card with the count and both device names + readable labels.
    expect(await screen.findByText(/2 events/i)).toBeInTheDocument()
    expect(screen.getByText('Backdoor')).toBeInTheDocument()
    expect(screen.getByText('Indoor cam')).toBeInTheDocument()
    expect(screen.getByText(/Motion · human/i)).toBeInTheDocument()
    expect(screen.getByText(/Contact opened/i)).toBeInTheDocument()
  })

  it('does not show a count for a single-alert incident', async () => {
    const alerts: Alert[] = [alert({ id: 'a1', groupId: 'solo' })]
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ alerts, nextCursor: null })) as unknown as typeof fetch

    render(<AlertsFeed onSessionExpired={() => {}} onOpenIncident={() => {}} />)

    // Backdoor appears in the header summary and the item row; the point of this
    // test is that there is no "N events" count for a single-alert incident.
    expect((await screen.findAllByText('Backdoor')).length).toBeGreaterThan(0)
    expect(screen.queryByText(/\d+ events/i)).not.toBeInTheDocument()
  })

  it('shows the empty state when there are no alerts', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ alerts: [], nextCursor: null })) as unknown as typeof fetch

    render(<AlertsFeed onSessionExpired={() => {}} onOpenIncident={() => {}} />)
    expect(await screen.findByText(/no alerts yet/i)).toBeInTheDocument()
  })

  it('shows an error state when the request fails', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 500 })) as unknown as typeof fetch

    render(<AlertsFeed onSessionExpired={() => {}} onOpenIncident={() => {}} />)
    expect(await screen.findByRole('alert')).toHaveTextContent(/could not load alerts/i)
  })

  it('opens the grouped incident in the Vault from the card header and from an alert row', async () => {
    const alerts: Alert[] = [
      alert({ id: 'a1', groupId: 'g1', deviceName: 'Backdoor', eventType: 'motion_detected', subType: 'human', createdAt: '2026-12-20T00:00:30Z' }),
      alert({ id: 'a2', groupId: 'g1', deviceName: 'Indoor cam', eventType: 'contact_sensor_faulted', createdAt: '2026-12-20T00:00:00Z' }),
    ]
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ alerts, nextCursor: null })) as unknown as typeof fetch
    const onOpenIncident = vi.fn()

    render(<AlertsFeed onSessionExpired={() => {}} onOpenIncident={onOpenIncident} />)

    fireEvent.click(await screen.findByRole('button', { name: /open 2 events from backdoor, indoor cam/i }))
    expect(onOpenIncident).toHaveBeenCalledWith('g1')

    fireEvent.click(screen.getByRole('button', { name: /open contact opened from indoor cam/i }))
    expect(onOpenIncident).toHaveBeenCalledTimes(2)
    expect(onOpenIncident).toHaveBeenLastCalledWith('g1')
  })

  it('opens a legacy alert without a group by its own alert id', async () => {
    const alerts: Alert[] = [
      alert({ id: 'legacy-1', groupId: null, deviceName: 'Front Door', eventType: 'button_press' }),
      alert({ id: 'legacy-2', groupId: '', deviceName: 'Backdoor', eventType: 'motion_detected' }),
    ]
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ alerts, nextCursor: null })) as unknown as typeof fetch
    const onOpenIncident = vi.fn()

    render(<AlertsFeed onSessionExpired={() => {}} onOpenIncident={onOpenIncident} />)

    // Two separate singleton cards, never merged into one empty-group card.
    fireEvent.click(await screen.findByRole('button', { name: /open doorbell press from front door,/i }))
    expect(onOpenIncident).toHaveBeenCalledWith('legacy-1')
    fireEvent.click(screen.getByRole('button', { name: /open motion from backdoor,/i }))
    expect(onOpenIncident).toHaveBeenLastCalledWith('legacy-2')
  })

  it('routes to session-expired on 401', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 401 })) as unknown as typeof fetch
    const onSessionExpired = vi.fn()

    render(<AlertsFeed onSessionExpired={onSessionExpired} onOpenIncident={() => {}} />)
    await waitFor(() => expect(onSessionExpired).toHaveBeenCalledTimes(1))
  })
})

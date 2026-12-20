import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import AlertsFeed from '../components/AlertsFeed'
import type { Alert } from '../api/watchdog'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function alert(partial: Partial<Alert> & { id: string; groupId: string }): Alert {
  return {
    deviceName: 'Backdoor',
    eventType: 'motion_detected',
    subType: null,
    eventTimeUtc: '2026-12-20T00:00:00Z',
    createdAt: '2026-12-20T00:00:00Z',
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

    render(<AlertsFeed onSessionExpired={() => {}} />)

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

    render(<AlertsFeed onSessionExpired={() => {}} />)

    // Backdoor appears in the header summary and the item row; the point of this
    // test is that there is no "N events" count for a single-alert incident.
    expect((await screen.findAllByText('Backdoor')).length).toBeGreaterThan(0)
    expect(screen.queryByText(/\d+ events/i)).not.toBeInTheDocument()
  })

  it('shows the empty state when there are no alerts', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ alerts: [], nextCursor: null })) as unknown as typeof fetch

    render(<AlertsFeed onSessionExpired={() => {}} />)
    expect(await screen.findByText(/no alerts yet/i)).toBeInTheDocument()
  })

  it('shows an error state when the request fails', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 500 })) as unknown as typeof fetch

    render(<AlertsFeed onSessionExpired={() => {}} />)
    expect(await screen.findByRole('alert')).toHaveTextContent(/could not load alerts/i)
  })

  it('routes to session-expired on 401', async () => {
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 401 })) as unknown as typeof fetch
    const onSessionExpired = vi.fn()

    render(<AlertsFeed onSessionExpired={onSessionExpired} />)
    await waitFor(() => expect(onSessionExpired).toHaveBeenCalledTimes(1))
  })
})

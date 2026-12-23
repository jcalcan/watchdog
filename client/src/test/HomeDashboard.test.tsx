import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, render, screen } from '@testing-library/react'
import HomeDashboard from '../components/HomeDashboard'
import { LinkState } from '../api/watchdog'

function json(body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status: 200,
    headers: { 'Content-Type': 'application/json' },
  })
}

const older = {
  groupId: 'g-old', startedAt: '2026-12-23T16:00:00Z', endedAt: '2026-12-23T16:00:30Z',
  eventCount: 1, deviceNames: ['Indoor cam'], eventTypes: ['motion_detected'],
  notificationStatus: 'sent', suppressedReason: null,
}
// Started earlier but has the newest activity (grouped doorbell press).
const newestActivity = {
  groupId: 'g-new', startedAt: '2026-12-23T15:59:00Z', endedAt: '2026-12-23T17:11:54Z',
  eventCount: 2, deviceNames: ['Front Door'], eventTypes: ['button_press'],
  notificationStatus: 'sent', suppressedReason: null,
}
const detail = (groupId: string) => ({
  groupId, startedAt: newestActivity.startedAt, endedAt: newestActivity.endedAt,
  alerts: [], timeline: [], notificationStatus: 'sent', suppressedReason: null,
  notificationSentAt: null, mediaNote: '', media: [],
})

afterEach(() => vi.restoreAllMocks())

describe('HomeDashboard latest incident', () => {
  it('shows newest activity across all devices and refetches on focus', async () => {
    let incidents = [older, newestActivity]
    globalThis.fetch = vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/vault/incidents/')) return Promise.resolve(json(detail(url.split('/').pop()!)))
      if (url.includes('/api/vault/incidents')) return Promise.resolve(json(incidents))
      if (url.includes('/api/devices')) return Promise.resolve(json([]))
      if (url.includes('/api/alerts')) return Promise.resolve(json({ alerts: [], nextCursor: null }))
      if (url.includes('health-summary')) return Promise.resolve(json([]))
      if (url.includes('/api/notifications/snoozes')) return Promise.resolve(json([]))
      return Promise.resolve(json({}))
    }) as unknown as typeof fetch

    render(
      <HomeDashboard
        linkState={LinkState.Claimed}
        onNavigate={() => {}}
        onViewReport={() => {}}
        onSessionExpired={() => {}}
      />,
    )
    expect(await screen.findByText(/front door/i)).toBeInTheDocument()

    // A newer incident lands while Home stays open; focus refetch shows it.
    incidents = [{
      ...newestActivity, groupId: 'g-fresh', endedAt: '2026-12-23T18:00:00Z',
      deviceNames: ['Backdoor'], eventTypes: ['contact_sensor_faulted'],
    }, newestActivity, older]
    await act(async () => {
      window.dispatchEvent(new Event('focus'))
    })
    expect(await screen.findByText(/backdoor/i)).toBeInTheDocument()
  })
})

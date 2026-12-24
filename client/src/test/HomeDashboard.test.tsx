import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen } from '@testing-library/react'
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
  it('whole status card opens Devices', async () => {
    const device = (id: string, name: string) => ({
      id, name, kind: null, powerType: 2, lastOnlineState: true,
      lastSeenAt: null, latestBatteryPercent: null, removedAt: null,
      latestSignalStrength: null, latestSampledAt: null, attention: [],
    })
    globalThis.fetch = vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/devices')) return Promise.resolve(json([
        device('d1', 'Backdoor'), device('d2', 'Indoor cam'), device('d3', 'Front Door'),
      ]))
      if (url.includes('/api/alerts')) return Promise.resolve(json({ alerts: [], nextCursor: null }))
      if (url.includes('health-summary')) return Promise.resolve(json([]))
      if (url.includes('/api/notifications/snoozes')) return Promise.resolve(json([]))
      return Promise.resolve(json([]))
    }) as unknown as typeof fetch
    const onNavigate = vi.fn()
    render(
      <HomeDashboard linkState={LinkState.Claimed} onNavigate={onNavigate}
        onViewReport={() => {}} onSessionExpired={() => {}} />,
    )
    const card = await screen.findByRole('button', {
      name: /devices: 3 devices online, all quiet\. open devices/i,
    })
    expect(card).toHaveTextContent('All quiet')
    fireEvent.click(card)
    expect(onNavigate).toHaveBeenCalledWith('devices')
  })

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
    expect(await screen.findByText(/front door doorbell press/i)).toBeInTheDocument()

    // A newer incident lands while Home stays open; focus refetch shows it.
    incidents = [{
      ...newestActivity, groupId: 'g-fresh', endedAt: '2026-12-23T18:00:00Z',
      deviceNames: ['Backdoor'], eventTypes: ['contact_sensor_faulted'],
    }, newestActivity, older]
    await act(async () => {
      window.dispatchEvent(new Event('focus'))
    })
    expect((await screen.findAllByText(/backdoor/i)).length).toBeGreaterThan(0)
  })

  it('shows every device snapshot and clip in a grouped incident', async () => {
    const grouped = {
      ...newestActivity, deviceNames: ['Front Door', 'Indoor cam', 'Backdoor'], eventCount: 3,
    }
    const media = (id: string, kind: string, deviceName: string, status = 'ready') => ({
      id, kind, status, unavailableReason: null, deviceName,
      eventAt: grouped.startedAt, contentType: null, fileName: null, sizeBytes: 10,
      sha256: null, mediaTimestampAt: null, mediaDurationMs: null, attemptCount: 1,
      nextAttemptAt: null, fetchedAt: null, expiresAt: null,
    })
    globalThis.fetch = vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/vault/incidents/')) return Promise.resolve(json({
        ...detail(grouped.groupId),
        media: [
          media('m1', 'snapshot', 'Front Door'), media('m2', 'clip', 'Front Door'),
          media('m3', 'snapshot', 'Indoor cam'), media('m4', 'clip', 'Indoor cam'),
          media('m5', 'snapshot', 'Backdoor', 'pending'),
        ],
      }))
      if (url.includes('/api/vault/incidents')) return Promise.resolve(json([grouped]))
      if (url.includes('/api/devices')) return Promise.resolve(json([]))
      if (url.includes('/api/alerts')) return Promise.resolve(json({ alerts: [], nextCursor: null }))
      if (url.includes('health-summary')) return Promise.resolve(json([]))
      if (url.includes('/api/notifications/snoozes')) return Promise.resolve(json([]))
      return Promise.resolve(json({}))
    }) as unknown as typeof fetch
    render(
      <HomeDashboard linkState={LinkState.Claimed} onNavigate={() => {}}
        onViewReport={() => {}} onSessionExpired={() => {}} />,
    )
    expect(await screen.findByAltText('Front Door snapshot')).toBeInTheDocument()
    expect(screen.getByAltText('Indoor cam snapshot')).toBeInTheDocument()
    expect(screen.getByLabelText('Front Door clip')).toBeInTheDocument()
    expect(screen.getByLabelText('Indoor cam clip')).toBeInTheDocument()
    expect(screen.getByText(/backdoor snapshot pending/i)).toBeInTheDocument()
  })
})

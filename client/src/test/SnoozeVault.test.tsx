import { afterEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import SnoozeBar, { remainingLabel } from '../components/SnoozeBar'
import IncidentVault from '../components/IncidentVault'
import { incidentSummaryText, type Device, type IncidentDetail } from '../api/watchdog'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

const device: Device = {
  id: 'd1',
  ringDeviceId: 'ring-x',
  name: 'Backdoor',
  kind: null,
  powerType: 1,
  lastOnlineState: true,
  lastSeenAt: null,
  latestBatteryPercent: 90,
  removedAt: null,
  attention: [],
}

afterEach(() => {
  vi.restoreAllMocks()
})

describe('SnoozeBar', () => {
  it('starts silence-all, shows countdown, and resumes', async () => {
    const endsAt = new Date(Date.now() + 30 * 60000).toISOString()
    const active = [{ deviceId: null, deviceName: null, startsAt: new Date().toISOString(), endsAt }]
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([])) // initial load
      .mockResolvedValueOnce(jsonResponse(active)) // POST 30m
      .mockResolvedValueOnce(jsonResponse([])) // DELETE resume
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<SnoozeBar devices={[device]} onSessionExpired={() => {}} />)
    expect(await screen.findByText('Alerts on')).toBeInTheDocument()

    fireEvent.click(screen.getAllByRole('button', { name: '30m' })[0])
    expect(await screen.findByText(/All silenced/)).toBeInTheDocument()
    expect(screen.getByText(/silenced until/)).toBeInTheDocument()
    const post = fetchMock.mock.calls[1]
    expect(String(post[0])).toContain('/api/notifications/snoozes')
    expect(JSON.parse(post[1].body)).toEqual({ deviceId: null, durationMinutes: 30 })

    fireEvent.click(screen.getByRole('button', { name: 'Resume now' }))
    await waitFor(() => expect(screen.getByText('Alerts on')).toBeInTheDocument())
  })

  it('per-device custom snooze sends device id and bounded minutes', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([]))
      .mockResolvedValueOnce(
        jsonResponse([
          {
            deviceId: 'd1',
            deviceName: 'Backdoor',
            startsAt: new Date().toISOString(),
            endsAt: new Date(Date.now() + 45 * 60000).toISOString(),
          },
        ]),
      )
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<SnoozeBar devices={[device]} onSessionExpired={() => {}} />)
    await screen.findByText('Alerts on')
    fireEvent.change(screen.getByLabelText(/Custom minutes for Backdoor/), {
      target: { value: '45' },
    })
    fireEvent.click(screen.getByRole('button', { name: 'Snooze Backdoor custom' }))
    expect(await screen.findByText(/45m left/)).toBeInTheDocument()
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({
      deviceId: 'd1',
      durationMinutes: 45,
    })
  })

  it('remainingLabel formats minutes and hours', () => {
    const now = Date.parse('2026-12-21T18:00:00Z')
    expect(remainingLabel('2026-12-21T18:30:00Z', now)).toBe('30m left')
    expect(remainingLabel('2026-12-21T19:05:00Z', now)).toBe('1h 5m left')
    expect(remainingLabel('2026-12-21T20:00:00Z', now)).toBe('2h left')
  })
})

describe('IncidentVault', () => {
  const summary = {
    groupId: 'g1',
    startedAt: '2026-12-21T18:00:00Z',
    endedAt: '2026-12-21T18:00:20Z',
    eventCount: 2,
    deviceNames: ['Backdoor', 'Indoor cam'],
    eventTypes: ['contact_sensor_faulted', 'motion_detected'],
    notificationStatus: 'suppressed',
    suppressedReason: 'snoozed_all',
  }
  const detail: IncidentDetail = {
    groupId: 'g1',
    startedAt: summary.startedAt,
    endedAt: summary.endedAt,
    alerts: [],
    timeline: [
      { at: summary.startedAt, kind: 'alert', title: 'Contact opened', detail: null, deviceName: 'Backdoor' },
      { at: summary.endedAt, kind: 'delivery', title: 'Incident notification', detail: 'Suppressed (snoozed_all)', deviceName: null },
    ],
    notificationStatus: 'suppressed',
    suppressedReason: 'snoozed_all',
    notificationSentAt: null,
    mediaNote: 'No clip is stored in Watchdog. Ring clip availability for this incident is unknown.',
  }

  it('lists incidents, filters by search, and opens timeline detail', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([summary]))
      .mockResolvedValueOnce(jsonResponse([summary])) // search reload
      .mockResolvedValueOnce(jsonResponse(detail))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<IncidentVault devices={[device]} onSessionExpired={() => {}} />)
    expect(await screen.findByText(/2 events/)).toBeInTheDocument()
    expect(screen.getByText(/Suppressed · snoozed_all/)).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'backdoor' } })
    await waitFor(() =>
      expect(String(fetchMock.mock.calls[1][0])).toContain('q=backdoor'),
    )

    fireEvent.click(screen.getByRole('button', { name: 'Details' }))
    expect(await screen.findByText('Contact opened')).toBeInTheDocument()
    expect(screen.getByText(/Suppressed \(snoozed_all\)/)).toBeInTheDocument()
    expect(screen.getByText(/clip availability.*unknown/i)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Copy summary' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Download JSON' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Download CSV' })).toBeInTheDocument()
  })

  it('summary text is shareable and honest about media', () => {
    const text = incidentSummaryText({
      ...detail,
      alerts: [
        {
          id: 'a1', deviceName: 'Backdoor', eventType: 'contact_sensor_faulted',
          subType: null, eventTimeUtc: summary.startedAt, createdAt: summary.startedAt,
          groupId: 'g1',
        },
      ],
    })
    expect(text).toContain('Backdoor')
    expect(text).toContain('unknown')
    expect(text).not.toContain('ring-')
  })
})

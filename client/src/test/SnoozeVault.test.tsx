import { afterEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import SnoozeBar, { remainingLabel } from '../components/SnoozeBar'
import IncidentVault from '../components/IncidentVault'
import {
  humanizeTimelineDetail,
  incidentSummaryText,
  mediaUnavailableLabel,
  suppressedReasonLabel,
  type Device,
  type IncidentDetail,
} from '../api/watchdog'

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
    mediaNote: 'Snapshot and clip are stored in Watchdog and included in the report package.',
    media: [
      {
        id: 'm-snap', kind: 'snapshot', status: 'ready', unavailableReason: null,
        deviceName: 'Indoor cam', eventAt: summary.endedAt, contentType: 'image/jpeg',
        fileName: 'snapshot.jpg', sizeBytes: 12345, sha256: 'abc',
        mediaTimestampAt: summary.endedAt, mediaDurationMs: null, attemptCount: 1,
        nextAttemptAt: null, fetchedAt: summary.endedAt, expiresAt: null,
      },
      {
        id: 'm-clip', kind: 'clip', status: 'ready', unavailableReason: null,
        deviceName: 'Indoor cam', eventAt: summary.endedAt, contentType: 'video/mp4',
        fileName: 'clip.mp4', sizeBytes: 1048576, sha256: 'def',
        mediaTimestampAt: summary.endedAt, mediaDurationMs: 30000, attemptCount: 1,
        nextAttemptAt: null, fetchedAt: summary.endedAt, expiresAt: null,
      },
      {
        id: 'm-pending', kind: 'clip', status: 'unavailable',
        unavailableReason: 'recording_not_ready', deviceName: 'Indoor cam',
        eventAt: summary.endedAt, contentType: null, fileName: null, sizeBytes: null,
        sha256: null, mediaTimestampAt: null, mediaDurationMs: null, attemptCount: 4,
        nextAttemptAt: null, fetchedAt: null, expiresAt: null,
      },
    ],
  }

  it('lists incidents, filters by search, and opens timeline detail', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([summary]))
      .mockResolvedValueOnce(jsonResponse([])) // older-incidents probe
      .mockResolvedValueOnce(jsonResponse([summary])) // search reload
      .mockResolvedValueOnce(jsonResponse(detail))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<IncidentVault devices={[device]} onSessionExpired={() => {}} />)
    expect(await screen.findByText(/2 events/)).toBeInTheDocument()
    // Reason codes are humanized, and the badge sits with Details in the
    // actions row below the full-width heading, never beside it.
    const badge = screen.getByText(/Suppressed · Alerts silenced/)
    expect(screen.queryByText(/snoozed_all/)).not.toBeInTheDocument()
    const actions = badge.closest('.wd-incident-actions')
    expect(actions).not.toBeNull()
    expect(actions).toContainElement(screen.getByRole('button', { name: 'Details' }))
    expect(badge.closest('.wd-incident-headings')).toBeNull()

    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'backdoor' } })
    await waitFor(() =>
      expect(String(fetchMock.mock.calls[2][0])).toContain('q=backdoor'),
    )

    fireEvent.click(screen.getByRole('button', { name: 'Details' }))
    expect(await screen.findByText('Contact opened')).toBeInTheDocument()
    expect(screen.getByText(/Suppressed \(alerts silenced\)/)).toBeInTheDocument()
    expect(screen.queryByText(/snoozed_all/)).not.toBeInTheDocument()
    expect(screen.getByText(/included in the report package/i)).toBeInTheDocument()
    expect(screen.getByAltText('Indoor cam snapshot')).toBeInTheDocument()
    expect(screen.getByLabelText('Indoor cam clip')).toBeInTheDocument()
    expect(screen.getByText(/Recording not ready/)).toBeInTheDocument()
    expect(screen.queryByText(/recording_not_ready/)).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Copy summary' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Download JSON' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Download CSV' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Download report ZIP' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Fetch media' })).toBeInTheDocument()
  })

  it('groups From and To in one Date range control and filters by both', async () => {
    // Fresh Response per call: the older-incidents probe reads a second one.
    const fetchMock = vi.fn().mockImplementation(() => Promise.resolve(jsonResponse([summary])))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<IncidentVault devices={[device]} onSessionExpired={() => {}} />)
    expect(await screen.findByText(/2 events/)).toBeInTheDocument()

    // One accessible group, both dates inside it in From, arrow, To order,
    // so To is part of the same control instead of a loose filter field.
    const group = screen.getByRole('group', { name: 'Date range' })
    const from = within(group).getByLabelText('From')
    const to = within(group).getByLabelText('To')
    expect(group).toHaveClass('wd-vault-date-range')
    expect(from.compareDocumentPosition(to) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(group.querySelector('.wd-date-range-arrow')).toHaveAttribute('aria-hidden', 'true')
    // Not a fieldset: legend layout shifted the date inputs below the
    // other filters and fieldset min-content sizing overflowed phones.
    // From/To are prefix labels inside the input shells, so the group
    // shares the single label row of Search/Device/Event.
    expect(group.tagName).not.toBe('FIELDSET')
    expect(from.closest('.wd-date-field')).toHaveTextContent('From')
    expect(to.closest('.wd-date-field')).toHaveTextContent('To')
    expect(screen.getByLabelText('Search').closest('.wd-vault-filters')).not.toBeNull()

    fireEvent.change(from, { target: { value: '2026-12-01' } })
    fireEvent.change(to, { target: { value: '2026-12-29' } })
    await waitFor(() => {
      const url = String(fetchMock.mock.calls.at(-1)?.[0])
      expect(url).toContain('from=')
      expect(url).toContain('to=')
      expect(decodeURIComponent(url)).toContain('2026-12-01')
      expect(decodeURIComponent(url)).toContain('2026-12-29')
    })
  })

  it('arriving with initialGroupId shows that incident at the top, media included', async () => {
    // List does not contain the opened incident (older than the first page):
    // the focused panel must still show snapshot, clip, and timeline.
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([]))
      .mockResolvedValueOnce(jsonResponse(detail))
      .mockResolvedValueOnce(jsonResponse([])) // older-incidents probe
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(
      <IncidentVault devices={[device]} onSessionExpired={() => {}} initialGroupId="g1" />,
    )

    expect(await screen.findByLabelText('Opened incident')).toBeInTheDocument()
    expect(screen.getByAltText('Indoor cam snapshot')).toBeInTheDocument()
    expect(screen.getByLabelText('Indoor cam clip')).toBeInTheDocument()
    expect(screen.getAllByText('Contact opened').length).toBeGreaterThan(0)
    expect(String(fetchMock.mock.calls[1][0])).toContain('/api/vault/incidents/g1')
  })

  it('opens on the past 30 minutes and loads older incidents a page at a time', async () => {
    const minutesAgo = (m: number) => new Date(Date.now() - m * 60000).toISOString()
    const recent = { ...summary, groupId: 'recent', startedAt: minutesAgo(5), endedAt: minutesAgo(5) }
    const older = { ...summary, groupId: 'older', startedAt: minutesAgo(120), endedAt: minutesAgo(120) }
    const oldest = { ...summary, groupId: 'oldest', startedAt: minutesAgo(180), endedAt: minutesAgo(180) }
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([recent]))
      .mockResolvedValueOnce(jsonResponse([older])) // probe: older exists
      .mockResolvedValueOnce(jsonResponse([recent, older, oldest]))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<IncidentVault devices={[device]} onSessionExpired={() => {}} />)
    expect(
      await screen.findByText('Showing 1 incident from the past 30 minutes'),
    ).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Details' })).toHaveLength(1)
    // Default query is bounded to the past 30 minutes, one page + sentinel.
    const firstUrl = new URL(String(fetchMock.mock.calls[0][0]), 'http://localhost')
    const fromMs = Date.parse(firstUrl.searchParams.get('from')!)
    expect(Date.now() - fromMs).toBeGreaterThan(29 * 60000)
    expect(Date.now() - fromMs).toBeLessThan(31 * 60000)
    expect(firstUrl.searchParams.get('limit')).toBe('11')

    fireEvent.click(screen.getByRole('button', { name: 'Load older incidents' }))
    expect(
      await screen.findByText(/Showing 3 incidents · past 30 minutes plus older, back to/),
    ).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Details' })).toHaveLength(3)
    expect(screen.getByText('No older incidents.')).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: 'Load older incidents' }),
    ).not.toBeInTheDocument()
    // Crossing out of the window drops the from bound and grows the page.
    const loadUrl = new URL(String(fetchMock.mock.calls[2][0]), 'http://localhost')
    expect(loadUrl.searchParams.get('from')).toBeNull()
    expect(loadUrl.searchParams.get('limit')).toBe('12')
  })

  it('empty past 30 minutes still offers older incidents', async () => {
    const older = {
      ...summary,
      groupId: 'older',
      startedAt: new Date(Date.now() - 2 * 3600000).toISOString(),
      endedAt: new Date(Date.now() - 2 * 3600000).toISOString(),
    }
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([]))
      .mockResolvedValueOnce(jsonResponse([older])) // probe: older exists
      .mockResolvedValueOnce(jsonResponse([older]))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<IncidentVault devices={[device]} onSessionExpired={() => {}} />)
    expect(
      await screen.findByText('No incidents in the past 30 minutes'),
    ).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Load older incidents' }))
    expect(
      await screen.findByText(/Showing 1 incident · past 30 minutes plus older, back to/),
    ).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Details' })).toHaveLength(1)
  })

  it('search overrides the default window and pages matching incidents', async () => {
    const recent = {
      ...summary,
      groupId: 'recent',
      startedAt: new Date(Date.now() - 5 * 60000).toISOString(),
      endedAt: new Date(Date.now() - 5 * 60000).toISOString(),
    }
    const matches = Array.from({ length: 11 }, (_, i) => ({
      ...summary,
      groupId: `m${i}`,
      startedAt: new Date(Date.now() - (i + 1) * 3600000).toISOString(),
      endedAt: new Date(Date.now() - (i + 1) * 3600000).toISOString(),
    }))
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse([recent]))
      .mockResolvedValueOnce(jsonResponse([])) // older-incidents probe
      .mockResolvedValueOnce(jsonResponse(matches)) // 10 shown + sentinel
      .mockResolvedValueOnce(jsonResponse(matches)) // next page: all 11
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<IncidentVault devices={[device]} onSessionExpired={() => {}} />)
    await screen.findByText('Showing 1 incident from the past 30 minutes')

    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'backdoor' } })
    expect(
      await screen.findByText(/Showing 10 incidents matching your filters, back to/),
    ).toBeInTheDocument()
    const searchUrl = new URL(String(fetchMock.mock.calls[2][0]), 'http://localhost')
    expect(searchUrl.searchParams.get('q')).toBe('backdoor')
    // No 30-minute window bound once a filter is active.
    expect(searchUrl.searchParams.get('from')).toBeNull()

    fireEvent.click(screen.getByRole('button', { name: 'Load older incidents' }))
    expect(
      await screen.findByText(/Showing 11 incidents matching your filters, back to/),
    ).toBeInTheDocument()
    expect(screen.getByText('No older incidents.')).toBeInTheDocument()
    const loadUrl = new URL(String(fetchMock.mock.calls[3][0]), 'http://localhost')
    expect(loadUrl.searchParams.get('q')).toBe('backdoor')
    expect(loadUrl.searchParams.get('limit')).toBe('21')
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
    expect(text).toContain('snapshot ready')
    expect(text).toContain('clip.mp4')
    expect(text).not.toContain('ring-')
    expect(text).toContain('Suppressed (alerts silenced)')
    expect(text).not.toContain('snoozed_all')
    expect(text).not.toContain('recording_not_ready')
  })

  it('humanizes every suppression reason code, unknown ones included', () => {
    expect(suppressedReasonLabel('snoozed_all')).toBe('Alerts silenced')
    expect(suppressedReasonLabel('device_snoozed')).toBe('Device silenced')
    expect(suppressedReasonLabel('quiet_hours')).toBe('Quiet hours')
    expect(suppressedReasonLabel('device_muted')).toBe('Device muted')
    expect(suppressedReasonLabel('email_disabled')).toBe('Email alerts off')
    expect(suppressedReasonLabel('no_notifiable_event')).toBe('Event type not set to notify')
    expect(suppressedReasonLabel('no_recipient')).toBe('No recipient')
    expect(suppressedReasonLabel('some_future_code')).toBe('Some future code')
    expect(humanizeTimelineDetail('Suppressed (quiet_hours)')).toBe('Suppressed (quiet hours)')
    expect(humanizeTimelineDetail('Sent 2026-12-21 18:00 UTC')).toBe('Sent 2026-12-21 18:00 UTC')
    expect(mediaUnavailableLabel('recording_not_ready')).toBe('Recording not ready')
    expect(mediaUnavailableLabel('no_plan_coverage')).toBe('No plan coverage')
  })
})

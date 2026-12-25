import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'

const pushMock = vi.hoisted(() => ({
  state: 'unsubscribed' as string,
  enable: vi.fn(async () => 'subscribed'),
}))
vi.mock('../push', () => ({
  currentPushState: vi.fn(async () => pushMock.state),
  enablePush: pushMock.enable,
  disablePush: vi.fn(async () => 'unsubscribed'),
  isIos: () => false,
  isAndroid: () => true,
  isStandalone: () => false,
}))

import OnboardingChecklist, { PENDING_CLAIM_KEY } from '../components/OnboardingChecklist'

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

function statusBody(patch: Record<string, unknown> = {}) {
  return {
    linkState: 'claimed',
    deviceCount: 2,
    pushSubscriptionCount: 0,
    testPushSentAt: null,
    ringLinked: true,
    devicesDiscovered: true,
    phoneAlertsEnabled: false,
    testAlertSent: false,
    complete: false,
    ...patch,
  }
}

afterEach(() => {
  vi.restoreAllMocks()
  sessionStorage.clear()
  pushMock.state = 'unsubscribed'
  pushMock.enable.mockClear()
})

describe('OnboardingChecklist', () => {
  it('shows checklist with one primary action: enable phone alerts', async () => {
    globalThis.fetch = vi.fn(async () => json(statusBody())) as unknown as typeof fetch
    render(<OnboardingChecklist onSessionExpired={() => {}} onSignOut={() => {}} />)
    expect(await screen.findByText('Finish setup')).toBeInTheDocument()
    expect(screen.getByText('Connect your Ring account')).toBeInTheDocument()
    expect(screen.getByText(/2 devices found/)).toBeInTheDocument()
    const btn = await screen.findByRole('button', { name: /enable phone alerts/i })
    await userEvent.click(btn)
    await waitFor(() => expect(pushMock.enable).toHaveBeenCalled())
  })

  it('offers test alert once phone alerts are on and reports delivery', async () => {
    pushMock.state = 'subscribed'
    let calls = 0
    globalThis.fetch = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/push/test')) {
        return json({ configured: true, rateLimited: false, subscriptions: 1, sent: 1, failed: 0, pruned: 0, pending: 0 })
      }
      calls++
      return json(statusBody({
        pushSubscriptionCount: 1,
        phoneAlertsEnabled: true,
        testAlertSent: calls > 1,
        testPushSentAt: calls > 1 ? new Date().toISOString() : null,
        complete: calls > 1,
      }))
    }) as unknown as typeof fetch
    render(<OnboardingChecklist onSessionExpired={() => {}} onSignOut={() => {}} />)
    const btn = await screen.findByRole('button', { name: /send test alert/i })
    await userEvent.click(btn)
    expect(await screen.findByText(/test alert sent to 1 device/i)).toBeInTheDocument()
  })

  it('warns on empty unlinked household instead of silent confusion', async () => {
    sessionStorage.setItem(PENDING_CLAIM_KEY, '1')
    const onSignOut = vi.fn()
    globalThis.fetch = vi.fn(async () =>
      json(statusBody({
        linkState: 'unlinked', deviceCount: 0, ringLinked: false, devicesDiscovered: false,
      })),
    ) as unknown as typeof fetch
    render(<OnboardingChecklist onSessionExpired={() => {}} onSignOut={onSignOut} />)
    expect(await screen.findByText(/signed in with a different email/i)).toBeInTheDocument()
    expect(screen.getByText(/never merges accounts/i)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /different email/i }))
    expect(onSignOut).toHaveBeenCalled()
  })

  it('hides when setup is complete', async () => {
    globalThis.fetch = vi.fn(async () =>
      json(statusBody({
        pushSubscriptionCount: 1, phoneAlertsEnabled: true,
        testAlertSent: true, testPushSentAt: new Date().toISOString(), complete: true,
      })),
    ) as unknown as typeof fetch
    const { container } = render(
      <OnboardingChecklist onSessionExpired={() => {}} onSignOut={() => {}} />,
    )
    await waitFor(() => expect(container).toBeEmptyDOMElement())
  })

  it('explains iOS Home Screen step when push needs install', async () => {
    pushMock.state = 'ios-install'
    globalThis.fetch = vi.fn(async () => json(statusBody())) as unknown as typeof fetch
    render(<OnboardingChecklist onSessionExpired={() => {}} onSignOut={() => {}} />)
    expect(await screen.findByText(/Add to Home Screen/i)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /enable phone alerts/i })).not.toBeInTheDocument()
  })
  it('shows Android manual install fallback when no prompt fires', async () => {
    globalThis.fetch = vi.fn(async () => json(statusBody())) as unknown as typeof fetch
    render(<OnboardingChecklist onSessionExpired={() => {}} onSignOut={() => {}} />)
    expect(await screen.findByText(/Chrome menu, Install app/i)).toBeInTheDocument()
  })

})

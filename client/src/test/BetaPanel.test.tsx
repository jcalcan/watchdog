import { afterEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import BetaPanel from '../components/BetaPanel'
import BetaInvite from '../screens/BetaInvite'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

afterEach(() => {
  vi.restoreAllMocks()
  window.history.replaceState(null, '', '/')
})

describe('BetaPanel', () => {
  it('lets a tester submit feedback and hides admin tools', async () => {
    const calls: { url: string; body?: string }[] = []
    globalThis.fetch = vi.fn(async (url: string, init?: RequestInit) => {
      calls.push({ url: String(url), body: init?.body as string | undefined })
      if (String(url).includes('/api/beta/status')) {
        return jsonResponse({ isAdmin: false, inviteOnly: true, maxInvites: 9 })
      }
      return jsonResponse({ submitted: true })
    }) as unknown as typeof fetch

    render(<BetaPanel onSessionExpired={() => {}} />)
    expect(await screen.findByText('Beta feedback')).toBeInTheDocument()
    expect(screen.queryByText('Beta invites')).not.toBeInTheDocument()

    fireEvent.change(screen.getByPlaceholderText(/what happened/i), {
      target: { value: 'Grouped alert worked.' },
    })
    fireEvent.click(screen.getByRole('button', { name: /send feedback/i }))
    expect(await screen.findByText(/feedback sent/i)).toBeInTheDocument()
    const submit = calls.find((c) => c.url.includes('/api/beta/feedback'))
    expect(JSON.parse(submit!.body!)).toMatchObject({
      rating: 5,
      category: 'bug',
      message: 'Grouped alert worked.',
    })
  })

  it('admin sees slots, creates an invite, and gets the one-time link', async () => {
    let created = false
    globalThis.fetch = vi.fn(async (url: string, init?: RequestInit) => {
      const u = String(url)
      if (u.includes('/api/beta/status')) {
        return jsonResponse({ isAdmin: true, inviteOnly: true, maxInvites: 9 })
      }
      if (u.includes('/api/beta/admin/feedback')) return jsonResponse([])
      if (u.includes('/api/beta/admin/invites') && init?.method !== 'POST') {
        return jsonResponse({
          maxInvites: 9,
          slotsUsed: created ? 1 : 0,
          invites: created
            ? [{ id: 'i1', email: 'david@example.com', status: 'pending', createdAt: '2026-12-23T00:00:00Z', expiresAt: '2027-01-06T00:00:00Z', redeemedAt: null, revokedAt: null }]
            : [],
        })
      }
      created = true
      if (u.includes('/api/beta/admin/invites')) {
        return jsonResponse({
          id: 'i1',
          email: 'david@example.com',
          expiresAt: '2027-01-06T00:00:00Z',
          invitePath: '/beta?code=beta_secret',
          inviteCode: 'beta_secret',
        })
      }
      return jsonResponse({})
    }) as unknown as typeof fetch

    render(<BetaPanel onSessionExpired={() => {}} />)
    expect(await screen.findByText(/0 of 9 invite slots used/i)).toBeInTheDocument()

    fireEvent.change(screen.getByPlaceholderText('tester@example.com'), {
      target: { value: 'david@example.com' },
    })
    fireEvent.click(screen.getByRole('button', { name: /create invite/i }))
    await waitFor(() =>
      expect(screen.getByLabelText('Invite link')).toHaveValue(
        `${window.location.origin}/beta?code=beta_secret`,
      ),
    )
  })
})

describe('BetaInvite landing', () => {
  it('explains Ring sharing steps and binds sign-in to the invite', async () => {
    window.history.replaceState(null, '', '/beta?code=beta_abc')
    render(<BetaInvite />)
    expect(screen.getByText(/before you sign in/i)).toBeInTheDocument()
    expect(screen.getByText(/log in with ring/i)).toBeInTheDocument()
    expect(screen.getByText(/ring appstore, open watchdog/i)).toBeInTheDocument()
    expect(screen.getByText(/join the watchdog beta/i)).toBeInTheDocument()
  })

  it('missing code explains invite-only honestly', () => {
    window.history.replaceState(null, '', '/beta')
    render(<BetaInvite />)
    expect(screen.getByText(/invite only/i)).toBeInTheDocument()
  })
})

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import RingLinkCallback from '../screens/RingLinkCallback'

function setUrl(search: string) {
  // jsdom allows replaceState to change search without navigation.
  window.history.replaceState(null, '', `/ring/link${search}`)
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

beforeEach(() => {
  // A CSRF cookie so the completion call can echo it. jsdom supports assigning
  // document.cookie directly; defineProperty would throw on the second test.
  document.cookie = 'wd_csrf=csrf-123'
})

afterEach(() => {
  vi.restoreAllMocks()
  setUrl('')
})

describe('RingLinkCallback (/ring/link)', () => {
  it('completes the link when signed in and strips nonce/time from the URL', async () => {
    setUrl('?nonce=abc&time=1700000000000')
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({ linked: true }))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<RingLinkCallback signedIn={true} />)

    expect(await screen.findByText(/your ring account is connected/i, {}, { timeout: 3000 })).toBeInTheDocument()
    // Completion POSTed to the right endpoint with the CSRF header.
    const [url, init] = fetchMock.mock.calls[0]
    expect(String(url)).toContain('/auth/ring/complete')
    expect((init as RequestInit).method).toBe('POST')
    expect((init as RequestInit).headers).toMatchObject({ 'X-CSRF-Token': 'csrf-123' })
    // nonce/time removed from the visible URL after success.
    expect(window.location.search).toBe('')
  })

  it('shows sign-in (preserving params) when signed out', () => {
    setUrl('?nonce=abc&time=1700000000000')
    globalThis.fetch = vi.fn() as unknown as typeof fetch

    render(<RingLinkCallback signedIn={false} />)

    // Sign-in prompt is shown; the URL params are preserved for the return trip.
    expect(screen.getByText(/finish connecting your ring account/i)).toBeInTheDocument()
    expect(window.location.search).toContain('nonce=abc')
    expect(window.location.search).toContain('time=1700000000000')
  })

  it('renders a usable email form when signed out and forwards the pending return path', async () => {
    setUrl('?nonce=abc&time=1700000000000')
    const fetchMock = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 202 }))
    globalThis.fetch = fetchMock as unknown as typeof fetch

    render(<RingLinkCallback signedIn={false} />)

    // The signed-out callback shows a real email input + submit button (the
    // mobile gap: no visible form before this fix).
    const emailInput = screen.getByLabelText(/email/i)
    const submit = screen.getByRole('button', { name: /send sign-in code/i })
    expect(emailInput).toBeInTheDocument()

    const user = (await import('@testing-library/user-event')).default.setup()
    await user.type(emailInput, 'mobile@example.com')
    await user.click(submit)

    // Neutral sent state renders (usable on mobile), and the request carried the
    // pending /ring/link return path so the verified link resumes the claim.
    expect(
      await screen.findByText(/a code and link are on their way/i),
    ).toBeInTheDocument()
    const [, init] = fetchMock.mock.calls[0]
    const body = JSON.parse((init as RequestInit).body as string)
    expect(body.returnPath).toContain('/ring/link?')
    expect(body.returnPath).toContain('nonce=abc')
  })

  it('shows an expired message when the backend returns 400', async () => {
    setUrl('?nonce=stale&time=1700000000000')
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(jsonResponse({ title: 'Link expired' }, 400)) as unknown as typeof fetch

    render(<RingLinkCallback signedIn={true} />)
    expect(await screen.findByText(/connection link has expired/i, {}, { timeout: 3000 })).toBeInTheDocument()
  })

  it('shows a failure message for a replayed/invalid nonce (non-400 error)', async () => {
    setUrl('?nonce=replayed&time=1700000000000')
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 500 })) as unknown as typeof fetch

    render(<RingLinkCallback signedIn={true} />)
    expect(await screen.findByText(/couldn.t finish connecting/i, {}, { timeout: 3000 })).toBeInTheDocument()
  })

  it('routes to sign-in when completion returns 401 (session expired)', async () => {
    setUrl('?nonce=abc&time=1700000000000')
    globalThis.fetch = vi
      .fn()
      .mockResolvedValue(new Response(null, { status: 401 })) as unknown as typeof fetch

    render(<RingLinkCallback signedIn={true} />)
    expect(await screen.findByText(/session expired.*finish linking/i, {}, { timeout: 3000 })).toBeInTheDocument()
  })

  it('shows a missing-details message when nonce/time are absent', () => {
    setUrl('')
    globalThis.fetch = vi.fn() as unknown as typeof fetch

    render(<RingLinkCallback signedIn={true} />)
    expect(screen.getByText(/missing its verification details/i)).toBeInTheDocument()
  })
})

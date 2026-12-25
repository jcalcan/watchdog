import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import SignIn from '../screens/SignIn'

describe('SignIn (R1)', () => {
  beforeEach(() => {
    // Backend always answers 202; the UI must stay neutral regardless.
    globalThis.fetch = vi.fn().mockResolvedValue(
      new Response(null, { status: 202 }),
    ) as unknown as typeof fetch
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('shows a neutral confirmation after submitting an email', async () => {
    const user = userEvent.setup()
    render(<SignIn />)

    await user.type(screen.getByLabelText(/email/i), 'someone@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in code/i }))

    expect(
      await screen.findByText(/if that email can sign in, a code and link are on their way/i),
    ).toBeInTheDocument()
    // The form (and its submit button) is gone once the neutral state shows.
    expect(
      screen.queryByRole('button', { name: /send sign-in code/i }),
    ).not.toBeInTheDocument()
  })

  it('forwards a return path to the magic-link request when provided', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(null, { status: 202 }))
    globalThis.fetch = fetchMock as unknown as typeof fetch
    const user = userEvent.setup()

    render(<SignIn returnPath="/ring/link?nonce=abc&time=1700000000000" />)

    await user.type(screen.getByLabelText(/email/i), 'r@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in code/i }))

    await screen.findByText(/a code and link are on their way/i)
    const [, init] = fetchMock.mock.calls[0]
    const body = JSON.parse((init as RequestInit).body as string)
    expect(body).toMatchObject({
      email: 'r@example.com',
      returnPath: '/ring/link?nonce=abc&time=1700000000000',
    })
  })

  it('renders the session-expired message when routed here from a 401', () => {
    render(<SignIn sessionExpiredMessage="Your session expired. Please sign in again." />)
    expect(
      screen.getByText(/your session expired\. please sign in again\./i),
    ).toBeInTheDocument()
  })

  it('shows a numeric one-time-code entry after requesting, for PWA sign-in', async () => {
    const user = userEvent.setup()
    render(<SignIn />)

    await user.type(screen.getByLabelText(/email/i), 'pwa@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in code/i }))

    const codeInput = await screen.findByLabelText(/sign-in code/i)
    expect(codeInput).toHaveAttribute('autocomplete', 'one-time-code')
    expect(codeInput).toHaveAttribute('inputmode', 'numeric')
  })

  it('verifies the code and navigates to the bound return path', async () => {
    const assign = vi.fn()
    Object.defineProperty(window, 'location', {
      value: { ...window.location, assign },
      writable: true,
    })
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(new Response(null, { status: 202 }))
      .mockResolvedValueOnce(
        new Response(
          JSON.stringify({ signedIn: true, householdId: 'h1', returnPath: '/ring/link?nonce=abc&time=1' }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        ),
      )
    globalThis.fetch = fetchMock as unknown as typeof fetch
    const user = userEvent.setup()
    render(<SignIn returnPath="/ring/link?nonce=abc&time=1" />)

    await user.type(screen.getByLabelText(/email/i), 'pwa@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in code/i }))
    await user.type(await screen.findByLabelText(/sign-in code/i), '123456')
    await user.click(screen.getByRole('button', { name: /sign in with code/i }))

    await vi.waitFor(() => expect(assign).toHaveBeenCalledWith('/ring/link?nonce=abc&time=1'))
    const [url, init] = fetchMock.mock.calls[1]
    expect(String(url)).toContain('/auth/verify-code')
    expect(JSON.parse((init as RequestInit).body as string)).toEqual({
      email: 'pwa@example.com',
      code: '123456',
    })
  })

  it('shows a neutral error for a rejected code and stays on the screen', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(new Response(null, { status: 202 }))
      .mockResolvedValueOnce(new Response(null, { status: 400 }))
    globalThis.fetch = fetchMock as unknown as typeof fetch
    const user = userEvent.setup()
    render(<SignIn />)

    await user.type(screen.getByLabelText(/email/i), 'pwa@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in code/i }))
    await user.type(await screen.findByLabelText(/sign-in code/i), '000000')
    await user.click(screen.getByRole('button', { name: /sign in with code/i }))

    expect(
      await screen.findByText(/that code is invalid or expired/i),
    ).toBeInTheDocument()
    expect(screen.getByLabelText(/sign-in code/i)).toBeInTheDocument()
  })
  it('lets tester change email or request a new code after sending', async () => {
    const user = userEvent.setup()
    render(<SignIn />)
    await user.type(screen.getByLabelText(/email/i), 'wrong@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in code/i }))
    await user.click(await screen.findByRole('button', { name: /change email or request a new code/i }))
    expect(screen.getByLabelText(/email/i)).toHaveValue('wrong@example.com')
    expect(screen.getByRole('button', { name: /send sign-in code/i })).toBeInTheDocument()
  })

})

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
    await user.click(screen.getByRole('button', { name: /send sign-in link/i }))

    expect(
      await screen.findByText(/if that email can sign in, a link is on its way/i),
    ).toBeInTheDocument()
    // The form (and its submit button) is gone once the neutral state shows.
    expect(
      screen.queryByRole('button', { name: /send sign-in link/i }),
    ).not.toBeInTheDocument()
  })

  it('forwards a return path to the magic-link request when provided', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(null, { status: 202 }))
    globalThis.fetch = fetchMock as unknown as typeof fetch
    const user = userEvent.setup()

    render(<SignIn returnPath="/ring/link?nonce=abc&time=1700000000000" />)

    await user.type(screen.getByLabelText(/email/i), 'r@example.com')
    await user.click(screen.getByRole('button', { name: /send sign-in link/i }))

    await screen.findByText(/a link is on its way/i)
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
})

import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import LinkScreen from '../screens/LinkScreen'
import { LinkState } from '../api/watchdog'

describe('LinkScreen (R2)', () => {
  it('renders the unlinked state with linking instructions', () => {
    render(<LinkScreen linkState={LinkState.Unlinked} />)
    expect(screen.getByText(/no ring account is linked yet/i)).toBeInTheDocument()
    expect(screen.getByText(/linking instructions/i)).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: /unlink ring account/i }),
    ).not.toBeInTheDocument()
  })

  it('renders the awaiting state', () => {
    render(<LinkScreen linkState={LinkState.Awaiting} />)
    expect(
      screen.getByText(/waiting for your ring account link to complete/i),
    ).toBeInTheDocument()
  })

  it('renders the claimed state with an Unlink button', () => {
    render(<LinkScreen linkState={LinkState.Claimed} />)
    expect(
      screen.getByText(/your ring account is connected/i),
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: /unlink ring account/i }),
    ).toBeInTheDocument()
  })

  it('renders the needs_relink state with a re-link prompt', () => {
    render(<LinkScreen linkState={LinkState.NeedsRelink} />)
    expect(screen.getByText(/please re-link/i)).toBeInTheDocument()
    expect(screen.getByText(/re-linking instructions/i)).toBeInTheDocument()
  })
})

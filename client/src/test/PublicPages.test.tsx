import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import { LandingPage, PrivacyPage, SupportPage, TermsPage } from '../screens/PublicPages'

describe('public pages', () => {
  it('landing is honest, has founding CTA and features, no testimonials', () => {
    render(<LandingPage />)
    expect(screen.getByRole('heading', { name: /one clear alert/i })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /join the founding list/i })).toHaveAttribute(
      'href',
      'https://watchdog-for-ring.kit.com/founding-list',
    )
    for (const name of ['Verified Alerts', 'Health Guardian', 'Incident Vault', 'Snooze controls']) {
      expect(screen.getByRole('heading', { name })).toBeInTheDocument()
    }
    expect(screen.getByText(/\$39\.99 per year/)).toBeInTheDocument()
    expect(screen.getAllByText(/not endorsed by Ring/i).length).toBeGreaterThan(0)
    expect(screen.queryByText(/testimonial/i)).not.toBeInTheDocument()
  })

  it('privacy states token encryption, 90 day media retention, self-service export and deletion', () => {
    render(<PrivacyPage />)
    expect(screen.getByText(/AES-256-GCM/)).toBeInTheDocument()
    expect(screen.getByText(/deleted after 90 days/)).toBeInTheDocument()
    expect(screen.getByText(/Download all of your household data/)).toBeInTheDocument()
    expect(screen.getByText(/Delete your account yourself in Settings/)).toBeInTheDocument()
    expect(screen.queryByText(/does not exist yet/)).not.toBeInTheDocument()
    expect(screen.getByText(/Effective date:/)).toBeInTheDocument()
  })

  it('terms and support render with contact', () => {
    const { unmount } = render(<TermsPage />)
    expect(screen.getByText(/not a monitored alarm service/)).toBeInTheDocument()
    unmount()
    render(<SupportPage />)
    expect(screen.getAllByRole('link', { name: 'support@watchdogforring.com' }).length).toBeGreaterThan(0)
    expect(screen.getByText(/never send your Ring password/i)).toBeInTheDocument()
  })
})

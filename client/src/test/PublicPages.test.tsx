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
    for (const name of ['Verified Alerts', 'Health Guardian', 'Incident Vault', 'Snooze controls', 'Family and caregiver sharing']) {
      expect(screen.getByRole('heading', { name })).toBeInTheDocument()
    }
    expect(screen.getByText(/\$0\.99 per device per month/)).toBeInTheDocument()
    expect(screen.getByText(/3 day free trial that converts to paid unless/)).toBeInTheDocument()
    expect(screen.getByText(/Sensors are free add ons/)).toBeInTheDocument()
    expect(screen.queryByText(/39\.99/)).not.toBeInTheDocument()
    expect(screen.getAllByText(/not endorsed by Ring/i).length).toBeGreaterThan(0)
    expect(screen.queryByText(/testimonial/i)).not.toBeInTheDocument()
    // Honest Health Guardian promise: Ring confirmed Dec 23, 2026 that
    // camera/doorbell battery and signal are not exposed to partners.
    expect(screen.getByText(/moment a camera or doorbell goes offline/i)).toBeInTheDocument()
    expect(screen.getByText(/cannot warn before a camera battery dies/i)).toBeInTheDocument()
    expect(screen.queryByText(/before it quietly stops/i)).not.toBeInTheDocument()
    expect(screen.getByText(/no Ring account needed/i)).toBeInTheDocument()
    expect(screen.getByText(/view only access to exactly what you choose/i)).toBeInTheDocument()
    expect(screen.getByText(/Revoke access at any time/i)).toBeInTheDocument()
    expect(screen.getByText(/No facial recognition/i)).toBeInTheDocument()
  })

  it('privacy states token encryption, 90 day media retention, self-service export and deletion', () => {
    render(<PrivacyPage />)
    expect(screen.getByText(/AES-256-GCM/)).toBeInTheDocument()
    expect(screen.getByText(/deleted after 90 days/)).toBeInTheDocument()
    expect(screen.getByText(/Download all of your household data/)).toBeInTheDocument()
    expect(screen.getByText(/Delete your account yourself in Settings/)).toBeInTheDocument()
    expect(screen.queryByText(/does not exist yet/)).not.toBeInTheDocument()
    expect(screen.getByText(/Effective date:/)).toBeInTheDocument()
    expect(screen.getByText(/Amazon S3 stores incident/)).toBeInTheDocument()
    expect(screen.getByText(/does not report camera or doorbell battery/i)).toBeInTheDocument()
  })

  it('terms and support render with contact', () => {
    const { unmount } = render(<TermsPage />)
    expect(screen.getByText(/not a monitored alarm service/)).toBeInTheDocument()
    expect(screen.getByText(/Ring bills you, collects applicable/)).toBeInTheDocument()
    expect(screen.getByText(/No charge or deposit is made for joining the/)).toBeInTheDocument()
    expect(screen.queryByText(/39\.99/)).not.toBeInTheDocument()
    expect(screen.getByText(/deleted after 90 days by/)).toBeInTheDocument()
    unmount()
    render(<SupportPage />)
    expect(screen.getAllByRole('link', { name: 'support@watchdogalerts.app' }).length).toBeGreaterThan(0)
    expect(screen.getByText(/never send your Ring password/i)).toBeInTheDocument()
    expect(screen.getByText(/Camera battery shows not reported/i)).toBeInTheDocument()
    expect(screen.getByText(/Manage billing, refunds, and cancellation through Ring/)).toBeInTheDocument()
  })
})

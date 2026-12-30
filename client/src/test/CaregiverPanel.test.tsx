import { render, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import CaregiverPanel from '../components/CaregiverPanel'

const sharing = {
  invites: [],
  caregivers: [{
    memberId: 'm1', email: 'daughter@example.com',
    permissions: { canViewAlerts: true, canViewHealth: true, canViewVault: false, canReceiveAlerts: false },
    since: '2026-12-28T00:00:00Z', revokedAt: null,
  }],
  audit: [{ action: 'invite_accepted', actorEmail: 'daughter@example.com', targetEmail: 'daughter@example.com', createdAt: '2026-12-28T00:00:00Z' }],
}

describe('CaregiverPanel', () => {
  beforeEach(() => {
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      const body = url.includes('/households')
        ? [{ householdId: 'h1', role: 'owner', ownerEmail: 'owner@example.com', permissions: sharing.caregivers[0].permissions, current: true }]
        : sharing
      return { ok: true, status: 200, json: async () => body }
    }))
  })

  it('owner sees invite form, caregiver, revoke, and history', async () => {
    render(<CaregiverPanel role="owner" onSessionExpired={() => {}} />)
    expect(screen.getByText(/Invite a family member or caregiver/)).toBeInTheDocument()
    await waitFor(() => expect(screen.getAllByText(/daughter@example.com/).length).toBeGreaterThan(0))
    expect(screen.getByRole('button', { name: 'Revoke access now' })).toBeInTheDocument()
    expect(screen.getByText(/invite accepted/)).toBeInTheDocument()
  })

  it('caregiver sees view only explanation, no invite form', async () => {
    render(<CaregiverPanel role="caregiver" onSessionExpired={() => {}} />)
    await waitFor(() => expect(screen.getByText(/view only caregiver access/)).toBeInTheDocument())
    expect(screen.queryByRole('button', { name: 'Create caregiver invite' })).toBeNull()
  })
})

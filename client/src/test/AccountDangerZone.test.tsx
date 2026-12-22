import { describe, expect, it, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import AccountDangerZone from '../components/AccountDangerZone'

const downloadAccountExport = vi.fn()
const requestAccountDeletionCode = vi.fn()
const deleteAccount = vi.fn()

vi.mock('../api/watchdog', () => ({
  downloadAccountExport: (...args: unknown[]) => downloadAccountExport(...args),
  requestAccountDeletionCode: (...args: unknown[]) => requestAccountDeletionCode(...args),
  deleteAccount: (...args: unknown[]) => deleteAccount(...args),
  isSessionExpired: () => false,
  InvalidDeletionConfirmationError: class extends Error {},
}))

describe('AccountDangerZone', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    downloadAccountExport.mockResolvedValue(undefined)
    requestAccountDeletionCode.mockResolvedValue(undefined)
    deleteAccount.mockResolvedValue(undefined)
  })

  it('exports data on click', async () => {
    render(<AccountDangerZone onSessionExpired={vi.fn()} onDeleted={vi.fn()} />)
    fireEvent.click(screen.getByRole('button', { name: /download my data/i }))
    await waitFor(() => expect(downloadAccountExport).toHaveBeenCalledTimes(1))
    expect(await screen.findByText(/export download has started/i)).toBeInTheDocument()
  })

  it('requires typed DELETE and a 6 digit code before deleting', async () => {
    const onDeleted = vi.fn()
    render(<AccountDangerZone onSessionExpired={vi.fn()} onDeleted={onDeleted} />)

    fireEvent.click(screen.getByRole('button', { name: /delete my account…/i }))
    expect(screen.getByText(/this is permanent/i)).toBeInTheDocument()

    const deleteButton = screen.getByRole('button', {
      name: /permanently delete my account/i,
    })
    expect(deleteButton).toBeDisabled()

    fireEvent.click(screen.getByRole('button', { name: /email me a deletion code/i }))
    await waitFor(() => expect(requestAccountDeletionCode).toHaveBeenCalledTimes(1))
    expect(await screen.findByText(/deletion code was emailed/i)).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText(/type DELETE to confirm/i), {
      target: { value: 'delete' },
    })
    fireEvent.change(screen.getByLabelText(/6-digit code/i), {
      target: { value: '123456' },
    })
    expect(deleteButton).toBeDisabled()

    fireEvent.change(screen.getByLabelText(/type DELETE to confirm/i), {
      target: { value: 'DELETE' },
    })
    expect(deleteButton).toBeEnabled()
    fireEvent.click(deleteButton)
    await waitFor(() => expect(deleteAccount).toHaveBeenCalledWith('DELETE', '123456'))
    await waitFor(() => expect(onDeleted).toHaveBeenCalledTimes(1))
  })

  it('cancel returns to idle without deleting', () => {
    render(<AccountDangerZone onSessionExpired={vi.fn()} onDeleted={vi.fn()} />)
    fireEvent.click(screen.getByRole('button', { name: /delete my account…/i }))
    fireEvent.click(screen.getByRole('button', { name: /cancel/i }))
    expect(screen.getByRole('button', { name: /delete my account…/i })).toBeInTheDocument()
    expect(deleteAccount).not.toHaveBeenCalled()
  })
})

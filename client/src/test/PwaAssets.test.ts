import { describe, expect, it } from 'vitest'
import manifestRaw from '../../public/manifest.webmanifest?raw'
import sw from '../../public/sw.js?raw'

describe('PWA assets', () => {
  it('manifest is installable with icons', () => {
    const manifest = JSON.parse(manifestRaw)
    expect(manifest.name).toBe('Watchdog for Ring')
    expect(manifest.display).toBe('standalone')
    expect(manifest.icons.map((i: { sizes: string }) => i.sizes)).toContain('512x512')
    expect(manifest.icons.some((i: { purpose: string }) => i.purpose === 'maskable')).toBe(true)
  })

  it('service worker shows push and focuses dashboard on click', () => {
    expect(sw).toContain("addEventListener('push'")
    expect(sw).toContain('showNotification')
    expect(sw).toContain("addEventListener('notificationclick'")
    expect(sw).toContain('clients.openWindow')
  })
})

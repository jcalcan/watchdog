import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

const api = vi.hoisted(() => ({
  fetchPushConfig: vi.fn(async () => ({ configured: true, publicKey: 'key', subscriptionCount: 1 })),
  savePushSubscription: vi.fn(async () => undefined),
  deletePushSubscription: vi.fn(async () => undefined),
}))

vi.mock('../api/watchdog', () => api)

import { currentPushState } from '../push'

function stubBrowser(subscription: { toJSON: () => object } | null) {
  vi.stubGlobal('Notification', { permission: 'granted' })
  vi.stubGlobal('PushManager', class {})
  Object.defineProperty(window.navigator, 'serviceWorker', {
    configurable: true,
    value: {
      ready: Promise.resolve({
        pushManager: { getSubscription: async () => subscription },
      }),
    },
  })
}

describe('currentPushState', () => {
  beforeEach(() => {
    api.savePushSubscription.mockReset()
    api.savePushSubscription.mockResolvedValue(undefined)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('re-saves an existing browser subscription so server drift self-heals', async () => {
    const json = { endpoint: 'https://push.example/abc', keys: { p256dh: 'p', auth: 'a' } }
    stubBrowser({ toJSON: () => json })

    await expect(currentPushState()).resolves.toBe('subscribed')
    expect(api.savePushSubscription).toHaveBeenCalledWith(json)
  })

  it('reports unsubscribed when the server cannot save the subscription', async () => {
    stubBrowser({ toJSON: () => ({ endpoint: 'https://push.example/abc', keys: {} }) })
    api.savePushSubscription.mockRejectedValue(new Error('save failed'))

    await expect(currentPushState()).resolves.toBe('unsubscribed')
  })

  it('reports unsubscribed with no browser subscription and saves nothing', async () => {
    stubBrowser(null)

    await expect(currentPushState()).resolves.toBe('unsubscribed')
    expect(api.savePushSubscription).not.toHaveBeenCalled()
  })
})

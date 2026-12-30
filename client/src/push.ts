import { deletePushSubscription, fetchPushConfig, savePushSubscription } from './api/watchdog'

export function registerServiceWorker(): void {
  if ('serviceWorker' in navigator) {
    navigator.serviceWorker.register('/sw.js').catch(() => {
      // Push simply stays unavailable; dashboard + email keep working.
    })
  }
}

export function pushSupported(): boolean {
  return 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window
}

export function isIos(): boolean {
  return /iphone|ipad|ipod/i.test(navigator.userAgent)
}

export function isAndroid(): boolean {
  return /android/i.test(navigator.userAgent)
}

export function isStandalone(): boolean {
  return window.matchMedia('(display-mode: standalone)').matches
    || (navigator as { standalone?: boolean }).standalone === true
}

function urlBase64ToUint8Array(base64: string): Uint8Array {
  const padding = '='.repeat((4 - (base64.length % 4)) % 4)
  const raw = atob((base64 + padding).replace(/-/g, '+').replace(/_/g, '/'))
  return Uint8Array.from(raw, (c) => c.charCodeAt(0))
}

export type PushState =
  | 'unsupported' | 'unconfigured' | 'denied' | 'subscribed' | 'unsubscribed' | 'ios-install'

export async function currentPushState(): Promise<PushState> {
  if (!pushSupported()) return isIos() && !isStandalone() ? 'ios-install' : 'unsupported'
  const config = await fetchPushConfig()
  if (!config.configured || !config.publicKey) return 'unconfigured'
  if (Notification.permission === 'denied') return 'denied'
  const registration = await navigator.serviceWorker.ready
  const sub = await registration.pushManager.getSubscription()
  if (!sub) return 'unsubscribed'
  // Self-heal drift: the browser can hold a subscription the server never
  // saved (or rotated away from), which reads as "on for this device" while
  // pushes go to a stale endpoint. Re-saving is an idempotent upsert, so do
  // it on every state check. If the save fails, report unsubscribed so the
  // Enable button offers a retry instead of a false "on".
  try {
    await savePushSubscription(sub.toJSON())
  } catch {
    return 'unsubscribed'
  }
  return 'subscribed'
}

export async function enablePush(): Promise<PushState> {
  if (!pushSupported()) return isIos() && !isStandalone() ? 'ios-install' : 'unsupported'
  const config = await fetchPushConfig()
  if (!config.configured || !config.publicKey) return 'unconfigured'
  const permission = await Notification.requestPermission()
  if (permission !== 'granted') return 'denied'
  const registration = await navigator.serviceWorker.ready
  let sub = await registration.pushManager.getSubscription()
  if (!sub) {
    sub = await registration.pushManager.subscribe({
      userVisibleOnly: true,
      applicationServerKey: urlBase64ToUint8Array(config.publicKey) as BufferSource,
    })
  }
  await savePushSubscription(sub.toJSON())
  return 'subscribed'
}

export async function disablePush(): Promise<PushState> {
  if (!pushSupported()) return 'unsupported'
  const registration = await navigator.serviceWorker.ready
  const sub = await registration.pushManager.getSubscription()
  if (sub) {
    await deletePushSubscription(sub.endpoint).catch(() => undefined)
    await sub.unsubscribe()
  }
  return 'unsubscribed'
}

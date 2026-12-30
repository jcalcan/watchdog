/* Watchdog service worker: Web Push display + click-to-dashboard.
   No offline caching of authenticated data. */
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()))

/* If the browser rotates or drops the push subscription, resubscribe with
   the same application server key and re-save it, so the server stops
   sending to the stale endpoint. Best effort: if the CSRF cookie is not
   readable here, the app re-saves the subscription on its next state check. */
self.addEventListener('pushsubscriptionchange', (event) => {
  event.waitUntil((async () => {
    const key = event.oldSubscription && event.oldSubscription.options
      ? event.oldSubscription.options.applicationServerKey
      : null
    const sub = event.newSubscription
      || await self.registration.pushManager.subscribe({
        userVisibleOnly: true,
        ...(key ? { applicationServerKey: key } : {}),
      })
    let csrf = ''
    try {
      const cookie = self.cookieStore ? await self.cookieStore.get('wd_csrf') : null
      csrf = cookie ? cookie.value : ''
    } catch { /* app-side resync covers this */ }
    await fetch('/api/push/subscriptions', {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrf },
      body: JSON.stringify({ endpoint: sub.endpoint, keys: sub.toJSON().keys }),
    })
  })().catch(() => { /* next app open re-saves via currentPushState */ }))
})

self.addEventListener('push', (event) => {
  let data = {}
  try { data = event.data ? event.data.json() : {} } catch { data = {} }
  const title = data.title || 'Watchdog alert'
  const options = {
    body: data.body || 'Activity on your Ring devices.',
    icon: '/icon-192.png',
    badge: '/icon-192.png',
    tag: data.tag || 'watchdog',
    data: { url: data.url || '/' },
  }
  event.waitUntil(self.registration.showNotification(title, options))
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const url = (event.notification.data && event.notification.data.url) || '/'
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    for (const client of windows) {
      if ('focus' in client) {
        try { await client.navigate(url) } catch { /* cross-origin guard */ }
        return client.focus()
      }
    }
    return self.clients.openWindow(url)
  })())
})

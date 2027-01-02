// Demizon Service Worker – Web Push notifikace
// Registruje se automaticky přes push-notifications.js

// Without it an open site would keep the previous version until all its windows are closed.
self.addEventListener('install', () => self.skipWaiting());

self.addEventListener('push', event => {
    if (!event.data) return;

    let data;
    try {
        data = event.data.json();
    } catch {
        data = { title: 'Demizon', body: event.data.text(), url: '/' };
    }

    const options = {
        body: data.body || '',
        icon: '/icons/icon-192.png',
        badge: '/icons/badge-96.png',
        data: { url: data.url || '/' },
        requireInteraction: false,
    };

    event.waitUntil(self.registration.showNotification(data.title || 'Demizon', options));
});

self.addEventListener('notificationclick', event => {
    event.notification.close();
    const raw = event.notification.data?.url || '/';
    // Povolit jen relativní cesty – ochrana proti javascript: a data: URL
    const url = (typeof raw === 'string' && /^\/(?![/\\])/.test(raw)) ? raw : '/';
    event.waitUntil(openPage(url));
});

// The running home screen app goes to the page itself, a browser gets a new tab. Only the page knows which one it is.
async function openPage(url) {
    const windows = await clients.matchAll({ type: 'window', includeUncontrolled: true });
    for (const client of windows) {
        if (await openInApp(client, url)) {
            await client.focus().catch(() => {});
            return;
        }
    }
    await clients.openWindow(url);
}

// A page the phone has put to sleep does not answer in time, but it gets the message once it wakes up. The deadline
// is a bit shorter than the wait, so that an answer on its way is not missed.
function openInApp(client, url) {
    return new Promise(resolve => {
        const channel = new MessageChannel();
        channel.port1.onmessage = event => resolve(event.data);
        client.postMessage({ type: 'open', url, deadline: Date.now() + 400 }, [channel.port2]);
        setTimeout(() => resolve(false), 500);
    });
}

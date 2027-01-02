// Demizon – Web Push helper
// Volán z Blazor komponent přes JS Interop

window.demizonPush = {
    vapidPublicKey: null,
    _ownerKey: 'demizonPushOwner',

    // Registruje service worker a vrátí subscription jako JSON string.
    // O povolení žádá posluchač klepnutí na konci souboru, tady by na to už bylo pozdě.
    async subscribe(vapidPublicKey) {
        if (!('serviceWorker' in navigator) || !('PushManager' in window)) {
            return null;
        }

        try {
            this.vapidPublicKey = vapidPublicKey;

            const permission = await this._permission;
            if (permission !== 'granted') return null;

            const registration = await navigator.serviceWorker.register('/service-worker.js');
            await navigator.serviceWorker.ready;

            const subscription = await registration.pushManager.subscribe({
                userVisibleOnly: true,
                applicationServerKey: this._urlBase64ToUint8Array(vapidPublicKey),
            });

            return JSON.stringify(subscription);
        } catch (error) {
            console.error('Push subscription failed:', error);
            return null;
        }
    },

    // Odregistruje aktuální subscription
    async unsubscribe() {
        localStorage.removeItem(this._ownerKey);
        const subscription = await this._currentSubscription();
        if (!subscription) return false;
        return subscription.unsubscribe();
    },

    // Zjistí, zda je aktuálně aktivní subscription
    async getSubscription() {
        const subscription = await this._currentSubscription();
        return subscription ? JSON.stringify(subscription) : null;
    },

    // Komu a s jakým heslem se upozornění v tomhle prohlížeči zapnula, viz PushSubscriptionRestore.razor.
    // Po odhlášení je otisk null, viz SignOut.razor
    getOwner() {
        return JSON.parse(localStorage.getItem(this._ownerKey));
    },

    setOwner(memberId, fingerprint) {
        localStorage.setItem(this._ownerKey, JSON.stringify({ memberId, fingerprint }));
    },

    async _currentSubscription() {
        if (!('serviceWorker' in navigator)) return null;
        // Ne .ready: to se bez registrovaného service workeru nikdy nedokončí
        const registration = await navigator.serviceWorker.getRegistration();
        return await registration?.pushManager?.getSubscription() ?? null;
    },

    // Převod VAPID public key z base64url na Uint8Array
    _urlBase64ToUint8Array(base64String) {
        const padding = '='.repeat((4 - base64String.length % 4) % 4);
        const base64 = (base64String + padding).replace(/-/g, '+').replace(/_/g, '/');
        const rawData = atob(base64);
        return Uint8Array.from([...rawData].map(c => c.charCodeAt(0)));
    },

    // Stav povolení, 'unsupported', nebo 'install' na iPhonu a iPadu: tam upozornění umí až web přidaný na plochu
    getNotificationPermission() {
        if ('Notification' in window && 'PushManager' in window && 'serviceWorker' in navigator)
            return Notification.permission;
        return demizonApp.isIos() && !demizonApp.isInstalled() ? 'install' : 'unsupported';
    }
};

// iOS shows the permission prompt only when asked directly in the handler of a tap. Blazor gets the change of the
// switch over SignalR, which is too late, so the request starts here and subscribe() only waits for the answer.
function askForPushPermission(event) {
    if (!event.target.matches('[data-push-toggle] input')) return;
    // A click has already changed the checkbox. MudSwitch handles these keys itself and no click follows them.
    const turningOn = event.type === 'click'
        ? event.target.checked
        : !event.target.checked && [' ', 'Enter', 'ArrowRight'].includes(event.key);
    if (turningOn) demizonPush._permission = Notification.requestPermission();
}
document.addEventListener('click', askForPushPermission, true);
document.addEventListener('keydown', askForPushPermission, true);

// A tap on a notification while the site already runs from the home screen, see service-worker.js. A full load and not
// Blazor.navigateTo: after a while in the background the circuit is usually gone.
if ('serviceWorker' in navigator) {
    navigator.serviceWorker.onmessage = event => {
        if (event.data?.type !== 'open') return;
        // After the deadline the service worker has opened a new window. Only iOS has a single one, so the page it has
        // just woken up must go there itself.
        const open = demizonApp.isInstalled() && (demizonApp.isIos() || Date.now() < event.data.deadline);
        event.ports[0].postMessage(open);
        if (open) location.assign(event.data.url);
    };
}

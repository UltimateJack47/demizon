// Demizon – Web Push helper
// Volán z Blazor komponent přes JS Interop

window.demizonPush = {
    vapidPublicKey: null,
    _ownerKey: 'demizonPushOwner',

    // Registruje service worker a vrátí subscription jako JSON string
    async subscribe(vapidPublicKey) {
        if (!('serviceWorker' in navigator) || !('PushManager' in window)) {
            return null;
        }

        try {
            this.vapidPublicKey = vapidPublicKey;

            const registration = await navigator.serviceWorker.register('/service-worker.js');
            await navigator.serviceWorker.ready;

            const permission = await Notification.requestPermission();
            if (permission !== 'granted') return null;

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
    // Po odhlášení je otisk null, viz SignOutLink.razor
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

    // Podpora pro Append.Blazor.Notifications – zjistí stav povolení
    async getNotificationPermission() {
        if (!('Notification' in window)) return 'unsupported';
        return Notification.permission;
    }
};

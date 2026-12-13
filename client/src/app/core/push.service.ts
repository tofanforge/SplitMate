import { Injectable, NgZone, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { SwPush } from '@angular/service-worker';
import { Capacitor } from '@capacitor/core';
import { firstValueFrom } from 'rxjs';
import { ApiService } from './api.service';
import { isNativeApp, isPackagedApp } from './platform';

export type PushState = 'unsupported' | 'denied' | 'off' | 'on';

const PUSH_FLAG = 'sm.push';
const OS_FLAG = 'sm.osNotify';
const APP_TOKEN = 'sm.fcmToken';

function readText(key: string): string | null {
  try { return localStorage.getItem(key); } catch { return null; }
}
function writeText(key: string, value: string | null) {
  try { if (value) localStorage.setItem(key, value); else localStorage.removeItem(key); } catch { /* private mode */ }
}

function readFlag(key: string): boolean {
  try { return localStorage.getItem(key) === '1'; } catch { return false; }
}
function writeFlag(key: string, on: boolean) {
  try { if (on) localStorage.setItem(key, '1'); else localStorage.removeItem(key); } catch { /* private mode */ }
}

/**
 * Web Push for the browser / installed web app (works when Nuvoro is closed), plus a fallback that shows
 * system notifications from the live connection while the app is open in the background (desktop app, or
 * browsers without push support).
 */
@Injectable({ providedIn: 'root' })
export class PushService {
  private swPush = inject(SwPush);
  private api = inject(ApiService);
  private router = inject(Router);
  private zone = inject(NgZone);

  readonly hasNotificationApi = typeof window !== 'undefined' && 'Notification' in window;
  /**
   * The Android app gets push through Firebase Cloud Messaging instead of Web Push. (On iOS the plugin returns an
   * APNs token, which would need the Firebase iOS SDK; iPhone users get push from the Home Screen web app.)
   */
  readonly isAppPush = isNativeApp && Capacitor.getPlatform() === 'android';
  /** Real push needs the service worker (browser build) or Firebase (phone app); the desktop app has neither. */
  readonly pushSupported = this.isAppPush ||
    (this.swPush.isEnabled && typeof window !== 'undefined' && 'PushManager' in window && this.hasNotificationApi);
  /** iPhone/iPad Safari only allows push for apps added to the Home Screen. */
  readonly needsHomeScreen = !isPackagedApp && /iPhone|iPad|iPod/i.test(navigator.userAgent) &&
    !(window.matchMedia?.('(display-mode: standalone)').matches || (navigator as { standalone?: boolean }).standalone);

  readonly state = signal<PushState>(this.pushSupported ? 'off' : 'unsupported');
  readonly osNotifications = signal(readFlag(OS_FLAG) && this.hasNotificationApi && Notification.permission === 'granted');

  constructor() {
    if (this.isAppPush) {
      this.state.set(readFlag(PUSH_FLAG) ? 'on' : 'off');
      void this.listenForAppPush();
    } else if (this.pushSupported) {
      this.swPush.subscription.subscribe(sub => {
        this.state.set(sub ? 'on' : Notification.permission === 'denied' ? 'denied' : 'off');
        writeFlag(PUSH_FLAG, !!sub);
      });
    }
  }

  /** True when this device already gets real push, so the in-app fallback must not show a second notification. */
  get pushActiveHere(): boolean { return readFlag(PUSH_FLAG); }

  async enablePush(publicKey: string | null) {
    if (this.isAppPush) { await this.enableAppPush(); return; }
    if (!publicKey) throw new Error('Push is not set up on this server yet.');
    const sub = await this.swPush.requestSubscription({ serverPublicKey: publicKey });
    await this.register(sub);
  }

  async disablePush() {
    if (this.isAppPush) {
      const token = readText(APP_TOKEN);
      if (token) await this.api.removePushSubscription('fcm:' + token).catch(() => {});
      const { PushNotifications } = await import('@capacitor/push-notifications');
      await PushNotifications.unregister().catch(() => {});
      writeText(APP_TOKEN, null);
      writeFlag(PUSH_FLAG, false);
      this.state.set('off');
      return;
    }
    const sub = await firstValueFrom(this.swPush.subscription);
    if (sub) {
      await this.api.removePushSubscription(sub.endpoint).catch(() => {});
      await this.swPush.unsubscribe().catch(() => {});
    }
    writeFlag(PUSH_FLAG, false);
  }

  /** After signing in on a browser that is already subscribed, attach it to the new account. */
  async resync() {
    if (this.isAppPush) {
      if (readFlag(PUSH_FLAG)) await this.enableAppPush().catch(() => {});
      return;
    }
    if (!this.pushSupported) return;
    const sub = await firstValueFrom(this.swPush.subscription);
    if (sub) await this.register(sub).catch(() => {});
  }

  /** Called before logging out so this device stops getting the account's notifications. */
  async forgetDevice() {
    if (this.pushSupported) await this.disablePush().catch(() => {});
  }

  async setOsNotifications(on: boolean): Promise<boolean> {
    if (on && this.hasNotificationApi && Notification.permission !== 'granted') {
      on = (await Notification.requestPermission()) === 'granted';
    }
    writeFlag(OS_FLAG, on);
    this.osNotifications.set(on);
    return on;
  }

  /** Fallback system notification for an event received over the live connection. */
  showFromLiveEvent(title: string, body: string, tag: string, onClick: () => void) {
    if (!this.hasNotificationApi || this.pushActiveHere || !this.osNotifications()) return;
    if (document.visibilityState === 'visible' && document.hasFocus()) return; // the in-app toast is enough
    if (Notification.permission !== 'granted') return;
    const n = new Notification(title, { body, tag, icon: 'icons/icon-192x192.png' });
    n.onclick = () => { window.focus(); onClick(); n.close(); };
  }

  // ---------- Android app (Firebase Cloud Messaging) ----------

  private async enableAppPush() {
    const { PushNotifications } = await import('@capacitor/push-notifications');
    let perm = await PushNotifications.checkPermissions();
    if (perm.receive === 'prompt' || perm.receive === 'prompt-with-rationale') perm = await PushNotifications.requestPermissions();
    if (perm.receive !== 'granted') {
      this.state.set('denied');
      throw new Error('Notifications are blocked. Allow them for Nuvoro in your phone settings.');
    }
    await PushNotifications.createChannel({
      id: 'expenses', name: 'Expenses and payments', description: 'New expenses, changes, payments and reminders',
      importance: 4, visibility: 1, lights: true, vibration: true,
    }).catch(() => {});
    const token = await new Promise<string>((resolve, reject) => {
      const handles = [
        PushNotifications.addListener('registration', t => { void cleanup(); resolve(t.value); }),
        PushNotifications.addListener('registrationError', e => { void cleanup(); reject(new Error(e.error || 'Could not register for notifications.')); }),
      ];
      const cleanup = async () => { for (const h of handles) await (await h).remove(); };
      void PushNotifications.register();
    });
    await this.api.addAppPushToken(token, Capacitor.getPlatform());
    writeText(APP_TOKEN, token);
    writeFlag(PUSH_FLAG, true);
    this.state.set('on');
  }

  /** Tapping a notification opens the expense, group or friend it is about. */
  private async listenForAppPush() {
    try {
      const { PushNotifications } = await import('@capacitor/push-notifications');
      await PushNotifications.addListener('pushNotificationActionPerformed', action => {
        const path = action.notification.data?.['path'];
        if (typeof path === 'string' && path.startsWith('/')) this.zone.run(() => void this.router.navigateByUrl(path));
      });
    } catch { /* plugin missing in this build */ }
  }

  private async register(sub: PushSubscription) {
    const json = sub.toJSON();
    await this.api.addPushSubscription({ endpoint: sub.endpoint, p256dh: json.keys?.['p256dh'] ?? '', auth: json.keys?.['auth'] ?? '' });
    writeFlag(PUSH_FLAG, true);
  }
}

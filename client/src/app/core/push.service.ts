import { Injectable, inject, signal } from '@angular/core';
import { SwPush } from '@angular/service-worker';
import { firstValueFrom } from 'rxjs';
import { ApiService } from './api.service';
import { isPackagedApp } from './platform';

export type PushState = 'unsupported' | 'denied' | 'off' | 'on';

const PUSH_FLAG = 'sm.push';
const OS_FLAG = 'sm.osNotify';

function readFlag(key: string): boolean {
  try { return localStorage.getItem(key) === '1'; } catch { return false; }
}
function writeFlag(key: string, on: boolean) {
  try { if (on) localStorage.setItem(key, '1'); else localStorage.removeItem(key); } catch { /* private mode */ }
}

/**
 * Web Push for the browser / installed web app (works when SplitMate is closed), plus a fallback that shows
 * system notifications from the live connection while the app is open in the background (desktop app, or
 * browsers without push support).
 */
@Injectable({ providedIn: 'root' })
export class PushService {
  private swPush = inject(SwPush);
  private api = inject(ApiService);

  readonly hasNotificationApi = typeof window !== 'undefined' && 'Notification' in window;
  /** Real push needs the service worker, which the browser build has and the packaged apps don't. */
  readonly pushSupported = this.swPush.isEnabled && typeof window !== 'undefined' && 'PushManager' in window && this.hasNotificationApi;
  /** iPhone/iPad Safari only allows push for apps added to the Home Screen. */
  readonly needsHomeScreen = !isPackagedApp && /iPhone|iPad|iPod/i.test(navigator.userAgent) &&
    !(window.matchMedia?.('(display-mode: standalone)').matches || (navigator as { standalone?: boolean }).standalone);

  readonly state = signal<PushState>(this.pushSupported ? 'off' : 'unsupported');
  readonly osNotifications = signal(readFlag(OS_FLAG) && this.hasNotificationApi && Notification.permission === 'granted');

  constructor() {
    if (this.pushSupported) {
      this.swPush.subscription.subscribe(sub => {
        this.state.set(sub ? 'on' : Notification.permission === 'denied' ? 'denied' : 'off');
        writeFlag(PUSH_FLAG, !!sub);
      });
    }
  }

  /** True when this device already gets real push, so the in-app fallback must not show a second notification. */
  get pushActiveHere(): boolean { return readFlag(PUSH_FLAG); }

  async enablePush(publicKey: string) {
    const sub = await this.swPush.requestSubscription({ serverPublicKey: publicKey });
    await this.register(sub);
  }

  async disablePush() {
    const sub = await firstValueFrom(this.swPush.subscription);
    if (sub) {
      await this.api.removePushSubscription(sub.endpoint).catch(() => {});
      await this.swPush.unsubscribe().catch(() => {});
    }
    writeFlag(PUSH_FLAG, false);
  }

  /** After signing in on a browser that is already subscribed, attach it to the new account. */
  async resync() {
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

  private async register(sub: PushSubscription) {
    const json = sub.toJSON();
    await this.api.addPushSubscription({ endpoint: sub.endpoint, p256dh: json.keys?.['p256dh'] ?? '', auth: json.keys?.['auth'] ?? '' });
    writeFlag(PUSH_FLAG, true);
  }
}

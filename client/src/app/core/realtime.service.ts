import { Injectable, effect, inject, signal } from '@angular/core';
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { Router } from '@angular/router';
import { ToastController } from '@ionic/angular';
import { Subject, debounceTime } from 'rxjs';
import { ApiService } from './api.service';
import { AuthService } from './auth.service';
import { API_URL } from './config';
import { RealtimeEvent } from './models';
import { PushService } from './push.service';

/**
 * Keeps a SignalR connection open while signed in. Every change made by anyone that affects you
 * arrives here; pages subscribe to `changes` and reload their data.
 */
@Injectable({ providedIn: 'root' })
export class RealtimeService {
  private auth = inject(AuthService);
  private api = inject(ApiService);
  private toasts = inject(ToastController);
  private push = inject(PushService);
  private router = inject(Router);
  private connection: HubConnection | null = null;
  private readonly raw = new Subject<RealtimeEvent | null>();

  /** Debounced stream of "something changed" notifications. */
  readonly changes = this.raw.pipe(debounceTime(250));
  readonly unread = signal(0);
  readonly connected = signal(false);

  constructor() {
    effect(() => {
      if (this.auth.user()) {
        void this.start();
        void this.push.resync(); // a browser already subscribed to push now belongs to this account
      } else {
        void this.stop();
      }
    });

    // Catch up after the device wakes up or the tab becomes visible again.
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible' && this.auth.user()) {
        this.raw.next(null);
        if (this.connection?.state === HubConnectionState.Disconnected) void this.start();
      }
    });
  }

  /** Lets pages trigger a refresh after their own changes (e.g. when the socket is down). */
  notifyLocalChange() {
    this.raw.next(null);
    void this.refreshUnread();
  }

  async refreshUnread() {
    try { this.unread.set(await this.api.unreadCount()); } catch { /* ignore */ }
  }

  private async start() {
    if (this.connection && this.connection.state !== HubConnectionState.Disconnected) return;
    this.connection = new HubConnectionBuilder()
      .withUrl(`${API_URL}/hubs/notifications`, { accessTokenFactory: async () => (await this.auth.getAccessToken()) ?? '' })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000, 60000])
      .configureLogging(LogLevel.Warning)
      .build();

    this.connection.on('event', (evt: RealtimeEvent) => this.onEvent(evt));
    this.connection.onreconnected(() => { this.connected.set(true); this.raw.next(null); void this.refreshUnread(); });
    this.connection.onreconnecting(() => this.connected.set(false));
    this.connection.onclose(() => {
      this.connected.set(false);
      // Free hosts sleep; keep retrying slowly while signed in.
      setTimeout(() => { if (this.auth.user()) void this.start(); }, 15000);
    });

    try {
      await this.connection.start();
      this.connected.set(true);
      void this.refreshUnread();
    } catch {
      this.connected.set(false);
      setTimeout(() => { if (this.auth.user()) void this.start(); }, 15000);
    }
  }

  private async stop() {
    const c = this.connection;
    this.connection = null;
    this.unread.set(0);
    if (c) await c.stop().catch(() => {});
  }

  private async onEvent(evt: RealtimeEvent) {
    this.raw.next(evt);
    const a = evt.activity;
    if (a && !a.isRead && a.actor.id !== this.auth.user()?.id) {
      this.unread.update(n => n + 1);
      // In the background without real push on this device (e.g. the desktop app): show a system notification.
      const link = a.expenseId ? `/expenses/${a.expenseId}` : a.groupId ? `/groups/${a.groupId}` : '/tabs/activity';
      this.push.showFromLiveEvent(a.actor.name, a.summary, a.id, () => void this.router.navigateByUrl(link));
      const toast = await this.toasts.create({
        message: `${a.actor.name} ${a.summary}`,
        duration: 3500,
        position: 'top',
        color: 'dark',
        buttons: [{ text: 'OK', role: 'cancel' }],
      });
      await toast.present();
    }
  }
}

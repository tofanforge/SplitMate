import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import {
  IonBackButton, IonButton, IonButtons, IonContent, IonHeader, IonIcon, IonInput, IonItem, IonLabel, IonList,
  IonListHeader, IonNote, IonSegment, IonSegmentButton, IonSkeletonText, IonSpinner, IonTitle, IonToggle, IonToolbar,
} from '@ionic/angular';
import { ApiService } from '../core/api.service';
import { NotificationCategory, NotificationSettings } from '../core/models';
import { isDesktopApp, isNativeApp } from '../core/platform';
import { PushService } from '../core/push.service';
import { UiService } from '../core/ui.service';

type Channel = 'push' | 'email' | 'sms';

const CATEGORIES: { key: NotificationCategory; label: string; hint: string }[] = [
  { key: 'ExpenseAdded', label: 'New expenses', hint: 'Someone adds an expense that includes you' },
  { key: 'ExpenseChanged', label: 'Edited or deleted expenses', hint: 'An expense you are in is changed, deleted or restored' },
  { key: 'Payments', label: 'Payments', hint: 'Someone records, edits or deletes a payment with you' },
  { key: 'Comments', label: 'Comments', hint: 'Someone comments on an expense you are in' },
  { key: 'Groups', label: 'Groups & friends', hint: 'You are added to a group, groups change, new friends' },
  { key: 'Reminders', label: 'Reminders', hint: 'A friend reminds you to settle up' },
];

@Component({
  selector: 'sm-notifications',
  imports: [
    FormsModule, IonHeader, IonToolbar, IonTitle, IonButtons, IonBackButton, IonContent, IonList, IonListHeader, IonItem,
    IonLabel, IonNote, IonToggle, IonSegment, IonSegmentButton, IonButton, IonInput, IonIcon, IonSpinner, IonSkeletonText,
  ],
  template: `
    <ion-header>
      <ion-toolbar color="primary">
        <ion-buttons slot="start"><ion-back-button defaultHref="/tabs/account"></ion-back-button></ion-buttons>
        <ion-title>Notifications</ion-title>
      </ion-toolbar>
    </ion-header>
    <ion-content>
      @if (s(); as st) {
        <ion-list lines="full" inset="true">
          <ion-list-header>This device</ion-list-header>
          @if (push.pushSupported && (push.isAppPush ? st.appPushEnabled : st.pushEnabled)) {
            <ion-item>
              <ion-icon slot="start" name="notifications-outline"></ion-icon>
              <ion-toggle [checked]="push.state() === 'on'" (ionChange)="togglePush($event.detail.checked)" [disabled]="busy() || push.state() === 'denied'">
                <ion-label class="ion-text-wrap">Push notifications
                  <p class="muted small">Arrive even when Nuvoro is closed.</p>
                </ion-label>
              </ion-toggle>
            </ion-item>
            @if (push.state() === 'denied') {
              <ion-item lines="none"><ion-label class="ion-text-wrap small muted">{{ push.isAppPush ? 'Notifications are blocked for Nuvoro. Allow them in your phone settings (Apps → Nuvoro → Notifications), then come back.' : "Notifications are blocked for this site. Allow them in your browser's site settings, then come back." }}</ion-label></ion-item>
            }
          } @else if (push.needsHomeScreen) {
            <ion-item lines="none"><ion-icon slot="start" name="notifications-outline"></ion-icon>
              <ion-label class="ion-text-wrap small">On iPhone, first add Nuvoro to your Home Screen (Share → <b>Add to Home Screen</b>), open it from there, and turn on push here.</ion-label></ion-item>
          } @else if (push.hasNotificationApi && !isNative) {
            <ion-item>
              <ion-icon slot="start" name="notifications-outline"></ion-icon>
              <ion-toggle [checked]="push.osNotifications()" (ionChange)="toggleOs($event.detail.checked)">
                <ion-label class="ion-text-wrap">{{ isDesktop ? 'Desktop notifications' : 'Notifications while open' }}
                  <p class="muted small">Shown while Nuvoro is running in the background.</p>
                </ion-label>
              </ion-toggle>
            </ion-item>
          } @else {
            <ion-item lines="none"><ion-icon slot="start" name="notifications-outline"></ion-icon>
              <ion-label class="ion-text-wrap small muted">Live alerts appear while the app is open. For alerts when it's closed, use email or text messages below.</ion-label></ion-item>
          }
          <ion-item button detail="false" (click)="test()" [disabled]="busy()">
            <ion-icon slot="start" name="paper-plane-outline" color="primary"></ion-icon>
            <ion-label color="primary">Send me a test notification</ion-label>
          </ion-item>
        </ion-list>

        <ion-segment [value]="channel()" (ionChange)="channel.set($any($event.detail.value))" class="ion-padding-horizontal">
          <ion-segment-button value="push"><ion-label>Push</ion-label></ion-segment-button>
          <ion-segment-button value="email"><ion-label>Email</ion-label></ion-segment-button>
          <ion-segment-button value="sms"><ion-label>Text (SMS)</ion-label></ion-segment-button>
        </ion-segment>

        @if (channel() === 'sms') {
          <ion-list lines="full" inset="true">
            <ion-list-header>Phone number</ion-list-header>
            @if (!st.phoneCodeChannel) {
              <ion-item lines="none"><ion-label class="ion-text-wrap small muted">Phone numbers can't be verified on this server yet.</ion-label></ion-item>
            } @else if (st.phoneVerified) {
              <ion-item>
                <ion-icon slot="start" name="phone-portrait-outline"></ion-icon>
                <ion-label>{{ st.phoneNumber }} <p class="small" style="color: var(--ion-color-success)">Verified</p></ion-label>
                <ion-button slot="end" fill="clear" color="danger" (click)="removePhone()" [disabled]="busy()">Remove</ion-button>
              </ion-item>
            } @else {
              <ion-item>
                <ion-input label="Mobile number" labelPlacement="stacked" type="tel" inputmode="tel" autocomplete="tel"
                  placeholder="+91 98765 43210" [(ngModel)]="phone" [disabled]="codeSent()"></ion-input>
                @if (!codeSent()) {
                  <ion-button slot="end" (click)="sendCode()" [disabled]="busy() || !phone.trim()">Send code</ion-button>
                }
              </ion-item>
              @if (codeSent()) {
                <ion-item>
                  <ion-input label="6-digit code" labelPlacement="stacked" inputmode="numeric" autocomplete="one-time-code"
                    maxlength="6" [(ngModel)]="code"></ion-input>
                  <ion-button slot="end" (click)="verify()" [disabled]="busy() || code.trim().length < 6">Verify</ion-button>
                </ion-item>
                <ion-item lines="none">
                  <ion-label class="ion-text-wrap small muted">We sent a code {{ st.phoneCodeChannel === 'whatsapp' ? 'on WhatsApp' : 'by text message' }} to {{ phone }}. It expires in 3 minutes.</ion-label>
                  <ion-button slot="end" fill="clear" size="small" (click)="codeSent.set(false)">Change number</ion-button>
                </ion-item>
              }
              <ion-item lines="none"><ion-label class="ion-text-wrap small muted">Include your country code. A verified number also lets you log in with a code instead of your password.</ion-label></ion-item>
            }
          </ion-list>
        }

        <ion-list lines="full" inset="true">
          <ion-list-header>{{ channelTitle() }}</ion-list-header>
          @if (channel() === 'email' && !st.emailEnabled) {
            <ion-item lines="none"><ion-label class="ion-text-wrap small muted">Email isn't set up on this server yet; your choices are saved for when it is.</ion-label></ion-item>
          }
          @if (channel() === 'push' && !(push.isAppPush ? st.appPushEnabled : st.pushEnabled)) {
            <ion-item lines="none"><ion-label class="ion-text-wrap small muted">Push isn't set up on this server yet; your choices are saved for when it is.</ion-label></ion-item>
          }
          @for (c of categories; track c.key) {
            <ion-item>
              <ion-toggle [checked]="isOn(c.key)" (ionChange)="toggle(c.key, $event.detail.checked)" [disabled]="busy() || smsLocked()">
                <ion-label class="ion-text-wrap">{{ c.label }}<p class="muted small">{{ c.hint }}</p></ion-label>
              </ion-toggle>
            </ion-item>
          }
          @if (smsLocked() && st.smsEnabled) {
            <ion-item lines="none"><ion-label class="ion-text-wrap small muted">Verify your phone number to choose text messages.</ion-label></ion-item>
          }
        </ion-list>
        <p class="center muted small ion-padding-horizontal">Everything also appears in your Activity tab and live in the app.</p>
      } @else {
        <div class="ion-padding"><ion-skeleton-text animated style="height:200px"></ion-skeleton-text></div>
      }
      @if (busy()) { <div class="center"><ion-spinner name="crescent"></ion-spinner></div> }
    </ion-content>`,
})
export class NotificationsPage {
  private api = inject(ApiService);
  private ui = inject(UiService);
  push = inject(PushService);

  readonly categories = CATEGORIES;
  readonly isDesktop = isDesktopApp;
  readonly isNative = isNativeApp;
  s = signal<NotificationSettings | null>(null);
  channel = signal<Channel>(this.push.pushSupported ? 'push' : 'email');
  busy = signal(false);
  codeSent = signal(false);
  phone = '';
  code = '';

  channelTitle = computed(() => ({ push: 'Push me when…', email: 'Email me when…', sms: 'Text me when…' })[this.channel()]);
  smsLocked = computed(() => this.channel() === 'sms' && !this.s()?.phoneVerified);

  constructor() { void this.load(); }

  private async load() {
    try { this.s.set(await this.api.notificationSettings()); } catch (e) { await this.ui.error(e); }
  }

  isOn(key: NotificationCategory) { return this.s()?.[this.channel()].includes(key) ?? false; }

  async toggle(key: NotificationCategory, on: boolean) {
    const st = this.s();
    if (!st) return;
    const ch = this.channel();
    const current = st[ch];
    if (current.includes(key) === on) return;
    const next = on ? [...current, key] : current.filter(k => k !== key);
    this.s.set({ ...st, [ch]: next });
    try {
      this.s.set(await this.api.updateNotificationSettings({ [ch]: next }));
    } catch (e) {
      this.s.set(st);
      await this.ui.error(e);
    }
  }

  async togglePush(on: boolean) {
    const st = this.s();
    if (!st || (!this.push.isAppPush && !st.pushPublicKey) || on === (this.push.state() === 'on')) return;
    await this.run(async () => {
      if (on) {
        await this.push.enablePush(st.pushPublicKey);
        await this.ui.toast('Push notifications are on for this device', 'success');
      } else {
        await this.push.disablePush();
        await this.ui.toast('Push notifications are off for this device');
      }
    }, () => this.push.state.set(this.push.state()));
  }

  async toggleOs(on: boolean) {
    const result = await this.push.setOsNotifications(on);
    if (on && !result) await this.ui.toast('Notifications are blocked. Allow them in your system or browser settings.', 'danger');
  }

  async sendCode() {
    await this.run(async () => {
      await this.api.sendPhoneCode(this.phone.trim());
      this.codeSent.set(true);
      this.code = '';
    });
  }

  async verify() {
    await this.run(async () => {
      this.s.set(await this.api.verifyPhone(this.phone.trim(), this.code.trim()));
      this.codeSent.set(false);
      await this.ui.toast('Phone number verified', 'success');
    });
  }

  async removePhone() {
    if (!(await this.ui.confirm('Remove phone number', 'You will stop getting text messages.', 'Remove', true))) return;
    await this.run(async () => { this.s.set(await this.api.removePhone()); });
  }

  async test() {
    await this.run(async () => {
      const r = await this.api.sendTestNotification();
      await this.ui.toast(`Test sent on ${r.channels} channel${r.channels === 1 ? '' : 's'}`, 'success');
    });
  }

  private async run(work: () => Promise<void>, onError?: () => void) {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await work();
    } catch (e) {
      onError?.();
      await this.ui.error(e);
    } finally {
      this.busy.set(false);
    }
  }
}

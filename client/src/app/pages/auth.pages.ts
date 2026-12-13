import { Component, ElementRef, OnDestroy, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { IonButton, IonContent, IonIcon, IonInput, IonSelect, IonSelectOption, IonSpinner, IonText } from '@ionic/angular';
import { AuthService } from '../core/auth.service';
import { ApiService } from '../core/api.service';
import { CURRENCIES } from '../core/format';
import { errorMessage } from '../core/http';
import { isPackagedApp } from '../core/platform';

declare const google: {
  accounts: { id: {
    initialize(o: { client_id: string; callback: (r: { credential: string }) => void }): void;
    renderButton(el: HTMLElement, o: Record<string, unknown>): void;
  } };
};

function loadGoogleScript(): Promise<void> {
  if ((window as unknown as { google?: unknown }).google) return Promise.resolve();
  return new Promise((resolve, reject) => {
    const s = document.createElement('script');
    s.src = 'https://accounts.google.com/gsi/client';
    s.async = true;
    s.onload = () => resolve();
    s.onerror = () => reject();
    document.head.appendChild(s);
  });
}

const AUTH_IMPORTS = [FormsModule, RouterLink, IonContent, IonInput, IonButton, IonText, IonSpinner, IonIcon];

@Component({
  selector: 'sm-login',
  imports: AUTH_IMPORTS,
  template: `
    <ion-content class="auth-page">
      <div class="auth-card">
        <div class="brand"><span class="brand-mark">N</span> Nuvoro</div>
        <h1>Log in</h1>
        <form (ngSubmit)="submit()">
          <ion-input label="Email address" labelPlacement="stacked" fill="outline" type="email" name="email"
            autocomplete="email" [(ngModel)]="email" required></ion-input>
          <ion-input label="Password" labelPlacement="stacked" fill="outline" type="password" name="password"
            autocomplete="current-password" [(ngModel)]="password" required></ion-input>
          @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
          <ion-button expand="block" type="submit" [disabled]="busy()">
            @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Log in }
          </ion-button>
        </form>
        @if (phoneEnabled()) {
          <ion-button expand="block" fill="outline" class="phone-btn" routerLink="/phone" [queryParams]="{ returnUrl }">
            <ion-icon slot="start" [name]="phoneChannel() === 'whatsapp' ? 'logo-whatsapp' : 'phone-portrait-outline'"></ion-icon>
            Continue with phone
          </ion-button>
        }
        <div #googleBtn class="google-btn"></div>
        <p class="center small"><a routerLink="/forgot-password">Forgot your password?</a></p>
        <p class="center small">New to Nuvoro? <a routerLink="/register" [queryParams]="{ returnUrl }">Sign up</a></p>
      </div>
    </ion-content>`,
})
export class LoginPage implements OnInit {
  private auth = inject(AuthService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  private googleBtn = viewChild<ElementRef<HTMLDivElement>>('googleBtn');
  phoneEnabled = computed(() => !!this.auth.config().phoneLoginEnabled);
  phoneChannel = computed(() => this.auth.config().phoneCodeChannel);
  email = '';
  password = '';
  returnUrl = this.route.snapshot.queryParamMap.get('returnUrl') ?? '/tabs/groups';
  busy = signal(false);
  error = signal('');

  ngOnInit() {
    void setupGoogle(this.auth, this.googleBtn, () => this.done(), e => this.error.set(e));
  }

  async submit() {
    this.error.set('');
    this.busy.set(true);
    try {
      await this.auth.login(this.email.trim(), this.password);
      await this.done();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  private done() {
    return this.router.navigateByUrl(this.returnUrl.startsWith('/') ? this.returnUrl : '/tabs/groups', { replaceUrl: true });
  }
}

async function setupGoogle(
  auth: AuthService,
  container: () => ElementRef<HTMLDivElement> | undefined,
  done: () => Promise<unknown>,
  onError: (m: string) => void,
) {
  // Google blocks its sign-in inside embedded app web views (Android/iOS/desktop shells),
  // so packaged apps use email + password; the browser/PWA version keeps "Continue with Google".
  if (isPackagedApp) return;
  // Wait briefly for /api/auth/config to arrive.
  for (let i = 0; i < 20 && !auth.config().googleClientId; i++) await new Promise(r => setTimeout(r, 150));
  const clientId = auth.config().googleClientId;
  const el = container()?.nativeElement;
  if (!clientId || !el) return;
  try {
    await loadGoogleScript();
    google.accounts.id.initialize({
      client_id: clientId,
      callback: async r => {
        try { await auth.google(r.credential); await done(); } catch (e) { onError(errorMessage(e)); }
      },
    });
    google.accounts.id.renderButton(el, { theme: 'outline', size: 'large', width: 300, text: 'continue_with' });
  } catch { /* Google script blocked */ }
}

@Component({
  selector: 'sm-register',
  imports: [...AUTH_IMPORTS, IonSelect, IonSelectOption],
  template: `
    <ion-content class="auth-page">
      <div class="auth-card">
        <div class="brand"><span class="brand-mark">N</span> Nuvoro</div>
        <h1>Create your account</h1>
        <form (ngSubmit)="submit()">
          <ion-input label="Your name" labelPlacement="stacked" fill="outline" name="name" autocomplete="name"
            [(ngModel)]="name" required></ion-input>
          <ion-input label="Email address" labelPlacement="stacked" fill="outline" type="email" name="email"
            autocomplete="email" [(ngModel)]="email" required></ion-input>
          <ion-input label="Password (8+ characters)" labelPlacement="stacked" fill="outline" type="password" name="password"
            autocomplete="new-password" [(ngModel)]="password" required minlength="8"></ion-input>
          <ion-select label="Default currency" labelPlacement="stacked" fill="outline" name="currency" [(ngModel)]="currency" interface="popover">
            @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
          </ion-select>
          @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
          <ion-button expand="block" type="submit" [disabled]="busy()">
            @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Sign up }
          </ion-button>
        </form>
        @if (phoneEnabled()) {
          <ion-button expand="block" fill="outline" class="phone-btn" routerLink="/phone" [queryParams]="{ returnUrl }">
            <ion-icon slot="start" [name]="phoneChannel() === 'whatsapp' ? 'logo-whatsapp' : 'phone-portrait-outline'"></ion-icon>
            Continue with phone
          </ion-button>
        }
        <div #googleBtn class="google-btn"></div>
        <p class="center small">Already have an account? <a routerLink="/login" [queryParams]="{ returnUrl }">Log in</a></p>
      </div>
    </ion-content>`,
})
export class RegisterPage implements OnInit {
  private auth = inject(AuthService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  private googleBtn = viewChild<ElementRef<HTMLDivElement>>('googleBtn');
  phoneEnabled = computed(() => !!this.auth.config().phoneLoginEnabled);
  phoneChannel = computed(() => this.auth.config().phoneCodeChannel);
  currencies = CURRENCIES;
  name = '';
  email = this.route.snapshot.queryParamMap.get('email') ?? '';
  password = '';
  currency = guessCurrency();
  returnUrl = this.route.snapshot.queryParamMap.get('returnUrl') ?? '/tabs/groups';
  busy = signal(false);
  error = signal('');

  ngOnInit() {
    void setupGoogle(this.auth, this.googleBtn, () => this.done(), e => this.error.set(e));
  }

  async submit() {
    this.error.set('');
    if (this.password.length < 8) { this.error.set('Passwords must be at least 8 characters.'); return; }
    this.busy.set(true);
    try {
      await this.auth.register(this.name.trim(), this.email.trim(), this.password, this.currency);
      await this.done();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  private done() {
    return this.router.navigateByUrl(this.returnUrl.startsWith('/') ? this.returnUrl : '/tabs/groups', { replaceUrl: true });
  }
}

function guessCurrency(): string {
  try {
    const region = new Intl.Locale(navigator.language).maximize().region;
    const map: Record<string, string> = {
      IN: 'INR', GB: 'GBP', AU: 'AUD', CA: 'CAD', JP: 'JPY', CN: 'CNY', SG: 'SGD', AE: 'AED', CH: 'CHF', NZ: 'NZD',
      ZA: 'ZAR', BR: 'BRL', MX: 'MXN', DE: 'EUR', FR: 'EUR', ES: 'EUR', IT: 'EUR', NL: 'EUR', IE: 'EUR', PK: 'PKR',
      BD: 'BDT', LK: 'LKR', NP: 'NPR', PH: 'PHP', MY: 'MYR', ID: 'IDR', TH: 'THB', KR: 'KRW', SA: 'SAR',
    };
    return (region && map[region]) || 'USD';
  } catch {
    return 'USD';
  }
}

@Component({
  selector: 'sm-forgot',
  imports: AUTH_IMPORTS,
  template: `
    <ion-content class="auth-page">
      <div class="auth-card">
        <div class="brand"><span class="brand-mark">N</span> Nuvoro</div>
        <h1>Reset your password</h1>
        @if (sent()) {
          <p>If an account exists for <b>{{ email }}</b>, we've emailed a link to reset your password.</p>
        } @else {
          <form (ngSubmit)="submit()">
            <ion-input label="Email address" labelPlacement="stacked" fill="outline" type="email" name="email"
              [(ngModel)]="email" required></ion-input>
            @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
            <ion-button expand="block" type="submit" [disabled]="busy()">Send reset link</ion-button>
          </form>
        }
        <p class="center small"><a routerLink="/login">Back to log in</a></p>
      </div>
    </ion-content>`,
})
export class ForgotPasswordPage {
  private api = inject(ApiService);
  email = '';
  busy = signal(false);
  sent = signal(false);
  error = signal('');

  async submit() {
    this.busy.set(true);
    this.error.set('');
    try {
      await this.api.forgotPassword(this.email.trim());
      this.sent.set(true);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'sm-reset',
  imports: AUTH_IMPORTS,
  template: `
    <ion-content class="auth-page">
      <div class="auth-card">
        <div class="brand"><span class="brand-mark">N</span> Nuvoro</div>
        <h1>Choose a new password</h1>
        @if (done()) {
          <p>Your password has been changed.</p>
          <ion-button expand="block" routerLink="/login">Log in</ion-button>
        } @else {
          <form (ngSubmit)="submit()">
            <ion-input label="New password (8+ characters)" labelPlacement="stacked" fill="outline" type="password"
              name="password" autocomplete="new-password" [(ngModel)]="password" required></ion-input>
            @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
            <ion-button expand="block" type="submit" [disabled]="busy()">Save password</ion-button>
          </form>
        }
      </div>
    </ion-content>`,
})
export class ResetPasswordPage {
  private api = inject(ApiService);
  private route = inject(ActivatedRoute);
  password = '';
  busy = signal(false);
  done = signal(false);
  error = signal('');

  async submit() {
    const q = this.route.snapshot.queryParamMap;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.api.resetPassword(q.get('email') ?? '', q.get('token') ?? '', this.password);
      this.done.set(true);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}

/** Log in or sign up with a phone number: the code arrives on WhatsApp (or by SMS) and is typed in here. */
@Component({
  selector: 'sm-phone-login',
  imports: [...AUTH_IMPORTS, IonSelect, IonSelectOption],
  template: `
    <ion-content class="auth-page">
      <div class="auth-card">
        <div class="brand"><span class="brand-mark">N</span> Nuvoro</div>
        @switch (step()) {
          @case ('phone') {
            <h1>Continue with phone</h1>
            <p class="muted small">We'll send a 6-digit code {{ channelText() }}.</p>
            <form (ngSubmit)="send()" class="phone-form">
              <div class="phone-row">
                <ion-input class="cc" label="Code" labelPlacement="stacked" fill="outline" name="cc" inputmode="tel"
                  [(ngModel)]="countryCode" required></ion-input>
                <ion-input label="Mobile number" labelPlacement="stacked" fill="outline" type="tel" name="phone" inputmode="tel"
                  autocomplete="tel-national" placeholder="98765 43210" [(ngModel)]="number" required></ion-input>
              </div>
              @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
              <ion-button expand="block" type="submit" [disabled]="busy() || !number.trim()">
                @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Send code }
              </ion-button>
            </form>
          }
          @case ('code') {
            <h1>Enter the code</h1>
            <p class="muted small">We sent it {{ channelText() }} to <b>{{ phone }}</b>.</p>
            <form (ngSubmit)="verify()">
              <ion-input label="6-digit code" labelPlacement="stacked" fill="outline" name="code" inputmode="numeric"
                autocomplete="one-time-code" maxlength="6" [(ngModel)]="code" required></ion-input>
              @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
              <ion-button expand="block" type="submit" [disabled]="busy() || code.trim().length < 6">
                @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Continue }
              </ion-button>
            </form>
            <p class="center small">
              @if (resendIn() > 0) { Resend code in {{ resendIn() }}s } @else { <a href="" (click)="$event.preventDefault(); send()">Resend code</a> }
              · <a href="" (click)="$event.preventDefault(); changeNumber()">Change number</a>
            </p>
          }
          @case ('profile') {
            <h1>Create your account</h1>
            <p class="muted small">{{ phone }} is verified. Tell us your name to finish.</p>
            <form (ngSubmit)="register()">
              <ion-input label="Your name" labelPlacement="stacked" fill="outline" name="name" autocomplete="name"
                [(ngModel)]="name" required></ion-input>
              <ion-input label="Email (optional, for receipts and invites)" labelPlacement="stacked" fill="outline" type="email"
                name="email" autocomplete="email" [(ngModel)]="email"></ion-input>
              <ion-select label="Default currency" labelPlacement="stacked" fill="outline" name="currency" [(ngModel)]="currency" interface="popover">
                @for (c of currencies; track c) { <ion-select-option [value]="c">{{ c }}</ion-select-option> }
              </ion-select>
              @if (error()) { <ion-text color="danger"><p class="small">{{ error() }}</p></ion-text> }
              <ion-button expand="block" type="submit" [disabled]="busy() || !name.trim()">
                @if (busy()) { <ion-spinner name="crescent"></ion-spinner> } @else { Create account }
              </ion-button>
            </form>
          }
        }
        <p class="center small"><a routerLink="/login" [queryParams]="{ returnUrl }">Use email instead</a></p>
      </div>
    </ion-content>`,
})
export class PhoneLoginPage implements OnDestroy {
  private auth = inject(AuthService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  currencies = CURRENCIES;
  step = signal<'phone' | 'code' | 'profile'>('phone');
  countryCode = '+91';
  number = '';
  phone = '';
  code = '';
  name = '';
  email = '';
  currency = guessCurrency();
  channel = signal(this.auth.config().phoneCodeChannel ?? 'whatsapp');
  resendIn = signal(0);
  returnUrl = this.route.snapshot.queryParamMap.get('returnUrl') ?? '/tabs/groups';
  busy = signal(false);
  error = signal('');
  private registrationToken = '';
  private timer?: ReturnType<typeof setInterval>;

  channelText() { return this.channel() === 'whatsapp' ? 'on WhatsApp' : 'by text message'; }

  async send() {
    this.error.set('');
    const cc = '+' + this.countryCode.replace(/\D/g, '');
    const local = this.number.replace(/\D/g, '').replace(/^0+/, '');
    // Accept a full number pasted with its country code, too.
    this.phone = this.number.trim().startsWith('+') ? '+' + this.number.replace(/\D/g, '') : cc + local;
    this.busy.set(true);
    try {
      const res = await this.auth.phoneStart(this.phone);
      this.channel.set(res.channel);
      this.code = '';
      this.step.set('code');
      this.startTimer(res.resendAfterSeconds);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  async verify() {
    this.error.set('');
    this.busy.set(true);
    try {
      const res = await this.auth.phoneVerify(this.phone, this.code.trim());
      if (res.user) { await this.done(); return; }
      this.registrationToken = res.registrationToken ?? '';
      this.step.set('profile');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  async register() {
    this.error.set('');
    this.busy.set(true);
    try {
      await this.auth.phoneRegister(this.registrationToken, this.name.trim(), this.email.trim() || null, this.currency);
      await this.done();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  changeNumber() {
    this.error.set('');
    this.step.set('phone');
  }

  ngOnDestroy() { clearInterval(this.timer); }

  private startTimer(seconds: number) {
    clearInterval(this.timer);
    this.resendIn.set(seconds);
    this.timer = setInterval(() => {
      this.resendIn.update(s => Math.max(0, s - 1));
      if (this.resendIn() === 0) clearInterval(this.timer);
    }, 1000);
  }

  private done() {
    return this.router.navigateByUrl(this.returnUrl.startsWith('/') ? this.returnUrl : '/tabs/groups', { replaceUrl: true });
  }
}

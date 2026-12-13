import { clearOfflineCache } from './offline';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_URL } from './config';
import { AuthResponse, Me, PhoneStartResponse, PublicConfig } from './models';

const ACCESS_KEY = 'sm.access';
const ACCESS_EXP_KEY = 'sm.accessExp';
const REFRESH_KEY = 'sm.refresh';

function read(key: string): string | null {
  try { return localStorage.getItem(key); } catch { return null; }
}
function write(key: string, value: string | null) {
  try { value === null ? localStorage.removeItem(key) : localStorage.setItem(key, value); } catch { /* private mode */ }
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private http = inject(HttpClient);
  private router = inject(Router);
  private refreshing: Promise<string | null> | null = null;

  readonly user = signal<Me | null>(null);
  readonly isLoggedIn = computed(() => this.user() !== null);
  readonly config = signal<PublicConfig>({ googleClientId: null, emailEnabled: false });

  constructor() {
    // Logging out in one tab logs out the others.
    window.addEventListener('storage', e => {
      if (e.key === REFRESH_KEY && !e.newValue && this.user()) {
        this.user.set(null);
        this.router.navigateByUrl('/login');
      }
    });
  }

  /** Runs once at startup: restores the session from the stored refresh token. */
  async init(): Promise<void> {
    this.http.get<PublicConfig>(`${API_URL}/api/auth/config`).subscribe({ next: c => this.config.set(c), error: () => {} });
    if (!read(REFRESH_KEY)) return;
    const token = await this.getAccessToken();
    if (!token) return;
    try {
      this.user.set(await firstValueFrom(this.http.get<Me>(`${API_URL}/api/auth/me`)));
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 401) this.clear();
    }
  }

  login(email: string, password: string) {
    return this.authenticate('login', { email, password });
  }

  register(name: string, email: string, password: string, defaultCurrency: string) {
    return this.authenticate('register', { name, email, password, defaultCurrency });
  }

  google(idToken: string) {
    return this.authenticate('google', { idToken });
  }

  /** Sends a login code to the number (WhatsApp, or SMS as a fallback). */
  phoneStart(phoneNumber: string) {
    return firstValueFrom(this.http.post<PhoneStartResponse>(`${API_URL}/api/auth/phone/start`, { phoneNumber }));
  }

  /** Signs in with the code. For a number without an account it returns a token to finish signing up. */
  async phoneVerify(phoneNumber: string, code: string): Promise<{ user: Me | null; registrationToken: string | null }> {
    const res = await firstValueFrom(this.http.post<{ auth: AuthResponse | null; registrationToken: string | null }>(
      `${API_URL}/api/auth/phone/verify`, { phoneNumber, code }));
    if (res.auth) { this.store(res.auth); return { user: res.auth.user, registrationToken: null }; }
    return { user: null, registrationToken: res.registrationToken };
  }

  phoneRegister(registrationToken: string, name: string, email: string | null, defaultCurrency: string) {
    return this.authenticate('phone/register', { registrationToken, name, email, defaultCurrency });
  }

  async logout() {
    const refreshToken = read(REFRESH_KEY);
    this.clear();
    if (refreshToken) {
      this.http.post(`${API_URL}/api/auth/logout`, { refreshToken }).subscribe({ error: () => {} });
    }
    await this.router.navigateByUrl('/login', { replaceUrl: true });
  }

  /** Returns a valid access token, refreshing it (once, shared across tabs) if it is about to expire. */
  async getAccessToken(): Promise<string | null> {
    const access = read(ACCESS_KEY);
    const exp = Number(read(ACCESS_EXP_KEY) || 0);
    if (access && exp - Date.now() > 60_000) return access;
    return this.refresh();
  }

  refresh(): Promise<string | null> {
    if (!this.refreshing) {
      this.refreshing = this.withLock(() => this.doRefresh()).finally(() => (this.refreshing = null));
    }
    return this.refreshing;
  }

  private async doRefresh(): Promise<string | null> {
    // Another tab may have refreshed while we waited for the lock.
    const access = read(ACCESS_KEY);
    const exp = Number(read(ACCESS_EXP_KEY) || 0);
    if (access && exp - Date.now() > 60_000) return access;

    const refreshToken = read(REFRESH_KEY);
    if (!refreshToken) return null;
    try {
      const res = await firstValueFrom(this.http.post<AuthResponse>(`${API_URL}/api/auth/refresh`, { refreshToken }));
      this.store(res);
      return res.accessToken;
    } catch (e) {
      if (e instanceof HttpErrorResponse && (e.status === 401 || e.status === 400)) {
        this.clear();
        this.router.navigateByUrl('/login');
      }
      return null;
    }
  }

  setUser(me: Me) {
    this.user.set(me);
  }

  private async authenticate(path: string, body: unknown): Promise<Me> {
    const res = await firstValueFrom(this.http.post<AuthResponse>(`${API_URL}/api/auth/${path}`, body));
    this.store(res);
    return res.user;
  }

  private store(res: AuthResponse) {
    write(ACCESS_KEY, res.accessToken);
    write(ACCESS_EXP_KEY, String(new Date(res.accessTokenExpiresAtUtc).getTime()));
    write(REFRESH_KEY, res.refreshToken);
    this.user.set(res.user);
  }

  private clear() {
    clearOfflineCache();
    write(ACCESS_KEY, null);
    write(ACCESS_EXP_KEY, null);
    write(REFRESH_KEY, null);
    this.user.set(null);
  }

  private withLock<T>(fn: () => Promise<T>): Promise<T> {
    const locks = (navigator as Navigator & { locks?: LockManager }).locks;
    return locks ? locks.request('splitmate-refresh', fn) : fn();
  }
}

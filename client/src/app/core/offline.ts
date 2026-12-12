import { HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { catchError, of, tap, throwError } from 'rxjs';
import { API_URL } from './config';

/**
 * Offline view: the last answer to each API read is kept on the device. Without a connection the app shows that
 * saved copy (read-only) instead of an error, and a banner says so. Changes still need a connection.
 */
const PREFIX = 'sm.cache:';
const INDEX = 'sm.cache.index';
const MAX_ENTRIES = 80;
const MAX_BYTES = 250_000;

export const offline = signal(false);

const SKIP = ['/api/auth/', '/api/rates', '/api/features', '/api/activity/unread-count'];

function remember(key: string, body: unknown) {
  try {
    const json = JSON.stringify(body);
    if (json.length > MAX_BYTES) return;
    const index: string[] = JSON.parse(localStorage.getItem(INDEX) ?? '[]').filter((k: string) => k !== key);
    index.push(key);
    while (index.length > MAX_ENTRIES) localStorage.removeItem(PREFIX + index.shift());
    localStorage.setItem(PREFIX + key, json);
    localStorage.setItem(INDEX, JSON.stringify(index));
  } catch {
    // Storage full or unavailable: offline view is best-effort.
  }
}

function recall(key: string): unknown | undefined {
  try {
    const json = localStorage.getItem(PREFIX + key);
    return json === null ? undefined : JSON.parse(json);
  } catch {
    return undefined;
  }
}

/** Removes every saved response (on logout, so the next person on this device sees nothing). */
export function clearOfflineCache() {
  try {
    const index: string[] = JSON.parse(localStorage.getItem(INDEX) ?? '[]');
    for (const k of index) localStorage.removeItem(PREFIX + k);
    localStorage.removeItem(INDEX);
  } catch { /* ignore */ }
  offline.set(false);
}

export const offlineInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.method !== 'GET' || req.responseType !== 'json' || !req.url.startsWith(API_URL) || SKIP.some(p => req.url.includes(p))) {
    return next(req);
  }
  const key = req.urlWithParams.slice(API_URL.length);
  return next(req).pipe(
    tap(event => {
      if (event instanceof HttpResponse) {
        offline.set(false);
        remember(key, event.body);
      }
    }),
    catchError(err => {
      if (err?.status === 0) {
        const cached = recall(key);
        if (cached !== undefined) {
          offline.set(true);
          return of(new HttpResponse({ status: 200, body: cached, url: req.urlWithParams }));
        }
      }
      return throwError(() => err);
    }),
  );
};

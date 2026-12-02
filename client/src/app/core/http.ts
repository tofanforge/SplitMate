import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, from, switchMap, throwError } from 'rxjs';
import { AuthService } from './auth.service';
import { API_URL } from './config';

const PUBLIC = ['/api/auth/login', '/api/auth/register', '/api/auth/google', '/api/auth/refresh',
  '/api/auth/logout', '/api/auth/forgot-password', '/api/auth/reset-password', '/api/auth/config'];

/** Adds the bearer token to API calls and retries once after refreshing on 401. */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.startsWith(API_URL) || PUBLIC.some(p => req.url.startsWith(API_URL + p))) return next(req);
  const auth = inject(AuthService);

  return from(auth.getAccessToken()).pipe(
    switchMap(token => next(token ? req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : req)),
    catchError(err => {
      if (!(err instanceof HttpErrorResponse) || err.status !== 401) return throwError(() => err);
      return from(auth.refresh()).pipe(
        switchMap(token => token
          ? next(req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }))
          : throwError(() => err)));
    }));
};

export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  return auth.isLoggedIn() ? true : inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};

export const guestGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  return auth.isLoggedIn() ? inject(Router).createUrlTree(['/tabs/groups']) : true;
};

/** Extracts a user-friendly message from an API error (ProblemDetails). */
export function errorMessage(err: unknown): string {
  if (err instanceof HttpErrorResponse) {
    if (err.status === 0) return "Can't reach the server. Check your connection and try again.";
    if (err.status === 429) return 'Too many attempts. Please wait a minute and try again.';
    const body = err.error as { title?: string; errors?: Record<string, string[]> } | null;
    if (body?.errors && !body.title) return Object.values(body.errors).flat().join(' ');
    if (body?.title) return body.title;
  }
  return 'Something went wrong. Please try again.';
}

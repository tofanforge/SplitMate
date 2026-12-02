declare global {
  interface Window { __SPLITMATE__?: { apiUrl?: string; webUrl?: string }; }
}

const env = window.__SPLITMATE__ ?? {};

/** API base URL. Set at build/deploy time in public/env.js (written by scripts/write-env.mjs). */
export const API_URL = (env.apiUrl || 'http://localhost:5271').replace(/\/+$/, '');

/**
 * Public URL of the web app, used for links shared with other people (invites).
 * Packaged apps (Android/iOS/desktop) don't have a public origin, so it must come from env.js there.
 */
export const WEB_URL = (env.webUrl || location.origin).replace(/\/+$/, '');

/** Light / dark appearance. "system" follows the phone or computer setting. */
export type ThemeMode = 'system' | 'light' | 'dark';

const KEY = 'sm.theme';
const media = typeof matchMedia === 'function' ? matchMedia('(prefers-color-scheme: dark)') : null;

export function getTheme(): ThemeMode {
  try { return (localStorage.getItem(KEY) as ThemeMode) || 'system'; } catch { return 'system'; }
}

export function applyTheme(mode: ThemeMode = getTheme()) {
  const dark = mode === 'dark' || (mode === 'system' && !!media?.matches);
  document.documentElement.classList.toggle('ion-palette-dark', dark);
  document.documentElement.dataset['theme'] = dark ? 'dark' : 'light';
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', dark ? '#0d1f1a' : '#127a5c');
}

export function setTheme(mode: ThemeMode) {
  try { localStorage.setItem(KEY, mode); } catch { /* private mode */ }
  applyTheme(mode);
}

media?.addEventListener('change', () => { if (getTheme() === 'system') applyTheme(); });

// Writes env.js into the built app (dist/splitmate/browser) from environment variables. Run after `ng build`.
// Used by Netlify (web), the mobile build (Android/iOS) and the desktop build (Windows/macOS).
//   API_URL  (required) your deployed API, e.g. https://splitmate-api.onrender.com
//   WEB_URL  (optional) public web app URL used in invite links; Netlify's own URL variable is used if unset.
import { existsSync, writeFileSync } from 'node:fs';

const trim = v => (v || '').trim().replace(/\/+$/, '');
const apiUrl = trim(process.env.API_URL);
const webUrl = trim(process.env.WEB_URL || process.env.URL);

if (!apiUrl) {
  console.error('API_URL is not set. Set it to your backend URL, e.g. https://splitmate-api.onrender.com');
  process.exit(1);
}

const config = { apiUrl, ...(webUrl ? { webUrl } : {}) };
const target = new URL('../dist/splitmate/browser/env.js', import.meta.url);
if (!existsSync(new URL('./', target))) {
  console.error('Run `ng build` first.');
  process.exit(1);
}
writeFileSync(target, `window.__SPLITMATE__ = ${JSON.stringify(config)};\n`);
console.log('env.js written:', config);

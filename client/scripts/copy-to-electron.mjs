// Copies the built web app into electron/www for packaging the desktop app.
import { cpSync, existsSync, rmSync } from 'node:fs';

const from = new URL('../dist/splitmate/browser/', import.meta.url);
const to = new URL('../electron/www/', import.meta.url);

if (!existsSync(from)) {
  console.error('Build the web app first (npm run build:desktop does this).');
  process.exit(1);
}
rmSync(to, { recursive: true, force: true });
cpSync(from, to, { recursive: true });
console.log('Copied web build to electron/www');

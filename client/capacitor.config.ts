import type { CapacitorConfig } from '@capacitor/cli';

// Android and iOS apps wrap the built web app (dist/splitmate/browser).
// Build with `npm run build:mobile` (needs API_URL pointing at your deployed API), then `npx cap open android|ios`.
const config: CapacitorConfig = {
  appId: 'app.splitmate.mobile',
  appName: 'SplitMate',
  webDir: 'dist/splitmate/browser',
  android: {
    // The API is served over HTTPS in production; keep cleartext off.
    allowMixedContent: false,
  },
  plugins: {
    SplashScreen: {
      launchShowDuration: 800,
      backgroundColor: '#1aa37a',
      showSpinner: false,
    },
    Keyboard: {
      resizeOnFullScreen: true,
    },
  },
};

export default config;

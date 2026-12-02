import { Capacitor } from '@capacitor/core';
import { Directory, Encoding, Filesystem } from '@capacitor/filesystem';
import { Share } from '@capacitor/share';
import { WEB_URL } from './config';

/** Running inside the Android/iOS app (Capacitor). */
export const isNativeApp = Capacitor.isNativePlatform();

/** Running inside the Windows/macOS desktop app (Electron). */
export const isDesktopApp = typeof navigator !== 'undefined' && /Electron/i.test(navigator.userAgent);

/** Running in any packaged app rather than a normal browser tab. */
export const isPackagedApp = isNativeApp || isDesktopApp;

/** Public link to a page of the web app (used for invite links people open on other devices). */
export function webLink(path: string): string {
  return `${WEB_URL}${path.startsWith('/') ? path : '/' + path}`;
}

/**
 * Shares a link with the OS share sheet when available; otherwise copies it.
 * Returns 'shared', 'copied' or 'cancelled'.
 */
export async function shareLink(title: string, url: string): Promise<'shared' | 'copied' | 'cancelled'> {
  try {
    if (isNativeApp) {
      await Share.share({ title, text: title, url, dialogTitle: title });
      return 'shared';
    }
    if (navigator.share && !isDesktopApp) {
      await navigator.share({ title, url });
      return 'shared';
    }
    await navigator.clipboard.writeText(url);
    return 'copied';
  } catch {
    return 'cancelled';
  }
}

/** Saves a text file: download in browsers/desktop, share sheet on phones (where downloads don't work). */
export async function saveTextFile(fileName: string, content: string, mimeType: string): Promise<void> {
  if (isNativeApp) {
    const written = await Filesystem.writeFile({
      path: fileName,
      data: content,
      directory: Directory.Cache,
      encoding: Encoding.UTF8,
    });
    await Share.share({ title: fileName, files: [written.uri], dialogTitle: 'Save or share export' });
    return;
  }
  const url = URL.createObjectURL(new Blob([content], { type: mimeType }));
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** One-time native setup: status bar colour and hiding the splash screen. */
export async function initNativeShell(): Promise<void> {
  if (!isNativeApp) return;
  try {
    const [{ StatusBar, Style }, { SplashScreen }] = await Promise.all([
      import('@capacitor/status-bar'),
      import('@capacitor/splash-screen'),
    ]);
    if (Capacitor.getPlatform() === 'android') {
      await StatusBar.setBackgroundColor({ color: '#17906b' });
    }
    await StatusBar.setStyle({ style: Style.Dark });
    await SplashScreen.hide();
  } catch {
    /* plugins unavailable: ignore */
  }
}

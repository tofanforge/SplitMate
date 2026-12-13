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

/** Opens a web page outside the app (system browser on phones, a new tab on the web). */
export async function openExternal(url: string): Promise<void> {
  if (isNativeApp) {
    const { Browser } = await import('@capacitor/browser');
    await Browser.open({ url });
  } else {
    window.open(url, '_blank', 'noopener');
  }
}

/**
 * Opens a payment-app link such as upi://pay. On Android the app shell hands non-web links to the system,
 * which shows the installed UPI apps (Google Pay, PhonePe, Paytm, BHIM…).
 */
export function openAppLink(url: string): void {
  window.location.href = url;
}

/**
 * WhatsApp "click to chat" link with the message filled in. Without a phone number WhatsApp lets the sender
 * pick the chat or group. Free: it needs no WhatsApp Business API account.
 */
export function whatsappLink(text: string, phone?: string | null): string {
  const digits = (phone ?? '').replace(/\D/g, '');
  return `https://wa.me/${digits}?text=${encodeURIComponent(text)}`;
}

/** Opens WhatsApp (the app on phones, WhatsApp Web or Desktop on computers) with a message ready to send. */
export function openWhatsApp(text: string, phone?: string | null): void {
  const url = whatsappLink(text, phone);
  // In the phone app the shell hands links to other sites to the system, which opens the WhatsApp app.
  if (isNativeApp) window.location.href = url;
  else window.open(url, '_blank', 'noopener');
}

/** Message inviting someone to join SplitMate. */
export function inviteMessage(name: string): string {
  return `Hi ${name}, I'm using SplitMate to split our expenses. Join me here: ${webLink('/register')}`;
}

/** UPI deep link that opens any UPI app with the payee, amount and note filled in. */
export function upiLink(upiId: string, name: string, amount: number, note: string): string {
  // Spaces as %20 (not "+") and a literal "@" in the payee address: some UPI apps show "+" as is.
  const enc = (v: string) => encodeURIComponent(v).replace(/%40/g, '@');
  const params: [string, string][] = [['pa', upiId], ['pn', name], ['am', amount.toFixed(2)], ['cu', 'INR'], ['tn', note.slice(0, 50)]];
  return 'upi://pay?' + params.map(([k, v]) => `${k}=${enc(v)}`).join('&');
}

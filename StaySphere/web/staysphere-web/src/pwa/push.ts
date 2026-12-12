import { api } from '@/api/client';
import type { PushConfig, SavePushSubscriptionRequest } from '@/api/types';

export type { PushConfig };

/**
 * What the push switch for this device can show:
 * unsupported (no Push API), needs-install (iPhone/iPad Safari outside the installed app), unavailable (not set up on
 * the server), blocked (the person denied permission), off, on.
 */
export type PushStatus = 'unsupported' | 'needs-install' | 'unavailable' | 'blocked' | 'off' | 'on';

export function pushSupported(): boolean {
  return typeof window !== 'undefined' && 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;
}

export async function getPushConfig(): Promise<PushConfig> {
  return api<PushConfig>('/push');
}

export async function currentSubscription(): Promise<PushSubscription | null> {
  if (!pushSupported()) return null;
  const registration = await navigator.serviceWorker.getRegistration();
  return (await registration?.pushManager.getSubscription()) ?? null;
}

export async function pushStatus(config: PushConfig | undefined, iosOutsideApp: boolean): Promise<PushStatus> {
  if (!pushSupported()) return iosOutsideApp ? 'needs-install' : 'unsupported';
  if (!config?.enabled) return 'unavailable';
  if (Notification.permission === 'denied') return 'blocked';
  return (await currentSubscription()) && Notification.permission === 'granted' ? 'on' : 'off';
}

/** Asks for permission, subscribes this browser with the server's key, and registers it with the API. */
export async function enablePush(config: PushConfig): Promise<void> {
  if (!config.enabled || !config.publicKey) throw new Error("Push notifications aren't available right now.");
  const permission = await Notification.requestPermission();
  if (permission !== 'granted') throw new Error(permission === 'denied'
    ? 'Notifications are blocked for StaySphere. Allow them in your browser’s site settings, then try again.'
    : 'Notifications were not turned on.');
  const registration = await navigator.serviceWorker.ready;
  const key = base64UrlToBytes(config.publicKey);
  let subscription = await registration.pushManager.getSubscription();
  if (subscription && !sameKey(subscription, key)) {
    await subscription.unsubscribe(); // subscribed under an older server key
    subscription = null;
  }
  subscription ??= await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
  await saveSubscription(subscription);
}

/** Turns push off for this browser, on the server and at the browser's push service. */
export async function disablePush(): Promise<void> {
  const subscription = await currentSubscription();
  if (!subscription) return;
  await api('/me/push-subscriptions', { method: 'DELETE', body: { endpoint: subscription.endpoint } }).catch(() => undefined);
  await subscription.unsubscribe();
}

/** Re-registers an existing subscription (e.g. the server dropped it after delivery failures). */
export async function syncPush(): Promise<void> {
  if (!pushSupported() || Notification.permission !== 'granted') return;
  const subscription = await currentSubscription();
  if (subscription) await saveSubscription(subscription).catch(() => undefined);
}

async function saveSubscription(subscription: PushSubscription) {
  const json = subscription.toJSON();
  const body: SavePushSubscriptionRequest = { endpoint: subscription.endpoint, p256dh: json.keys?.p256dh ?? '', auth: json.keys?.auth ?? '', device: deviceLabel(navigator.userAgent) };
  await api('/me/push-subscriptions', { method: 'PUT', body });
}

function sameKey(subscription: PushSubscription, key: Uint8Array): boolean {
  const current = subscription.options.applicationServerKey;
  if (!current) return false;
  const bytes = new Uint8Array(current);
  return bytes.length === key.length && bytes.every((b, i) => b === key[i]);
}

export function base64UrlToBytes(value: string): Uint8Array<ArrayBuffer> {
  const base64 = value.replace(/-/g, '+').replace(/_/g, '/').padEnd(Math.ceil(value.length / 4) * 4, '=');
  const raw = atob(base64);
  const bytes = new Uint8Array(new ArrayBuffer(raw.length));
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
}

/** "Chrome on Android", "Safari on iPhone" — shown nowhere sensitive; helps people recognise their devices. */
export function deviceLabel(userAgent: string): string {
  const browser = /Edg\//.test(userAgent) ? 'Edge'
    : /SamsungBrowser/.test(userAgent) ? 'Samsung Internet'
    : /Firefox\/|FxiOS/.test(userAgent) ? 'Firefox'
    : /OPR\//.test(userAgent) ? 'Opera'
    : /Chrome\/|CriOS/.test(userAgent) ? 'Chrome'
    : /Safari\//.test(userAgent) ? 'Safari'
    : 'Browser';
  const os = /Android/.test(userAgent) ? 'Android'
    : /iPhone|iPod/.test(userAgent) ? 'iPhone'
    : /iPad/.test(userAgent) ? 'iPad'
    : /Windows/.test(userAgent) ? 'Windows'
    : /Mac OS X|Macintosh/.test(userAgent) ? 'Mac'
    : /CrOS/.test(userAgent) ? 'ChromeOS'
    : /Linux/.test(userAgent) ? 'Linux'
    : 'device';
  return `${browser} on ${os}`;
}

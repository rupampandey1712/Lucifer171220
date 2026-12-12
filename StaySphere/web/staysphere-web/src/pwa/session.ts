import type { UserDto } from '@/api/types';
import { useAuthStore } from '@/lib/auth-store';

/** Must match CACHES.privateApi in sw-routes.ts (a test checks). The app doesn't import sw-routes so sw.js stays one file. */
export const PRIVATE_CACHE = 'ss-private';
/** Every cache the service worker fills at run time (the app shell itself stays). */
export const SAVED_DATA_CACHES = [PRIVATE_CACHE, 'ss-public', 'ss-media'];
const OFFLINE_USER = 'ss-offline-user';

/**
 * Who was signed in on this device, so the app can open their saved trips without a connection. Only the profile
 * (never a token) is kept; it's removed on sign-out and when the session ends.
 */
export function rememberUser(user: UserDto): void {
  try { localStorage.setItem(OFFLINE_USER, JSON.stringify(user)); } catch { /* storage blocked */ }
}

export function savedUser(): UserDto | null {
  try {
    const raw = localStorage.getItem(OFFLINE_USER);
    return raw ? (JSON.parse(raw) as UserDto) : null;
  } catch {
    return null;
  }
}

/** Removes everything this device keeps for the signed-in person: saved data, the offline profile, push. */
export async function forgetDevice(): Promise<void> {
  try { localStorage.removeItem(OFFLINE_USER); } catch { /* storage blocked */ }
  if (typeof caches !== 'undefined') await caches.delete(PRIVATE_CACHE).catch(() => false);
  // Unsubscribing at the push service makes the server's next push fail with 410, which deletes the row there too.
  if (typeof navigator !== 'undefined' && 'serviceWorker' in navigator) {
    const registration = await navigator.serviceWorker.getRegistration().catch(() => undefined);
    const subscription = await registration?.pushManager?.getSubscription().catch(() => null);
    await subscription?.unsubscribe().catch(() => false);
  }
}

/** Clears saved listings, photos and trips from this device (the person stays signed in). */
export async function clearSavedData(): Promise<void> {
  if (typeof caches === 'undefined') return;
  await Promise.all(SAVED_DATA_CACHES.map((name) => caches.delete(name)));
}

/** Keeps the offline profile in step with the session, and forgets the device when someone signs out. */
export function watchSession(): () => void {
  return useAuthStore.subscribe((state, previous) => {
    const was = previous.user?.id;
    const now = state.user?.id;
    if (was && was !== now) void forgetDevice();
    // Only a real session (with a token) is remembered; an offline-restored one is already saved.
    if (state.user && state.accessToken && (state.user !== previous.user || !previous.accessToken)) rememberUser(state.user);
  });
}

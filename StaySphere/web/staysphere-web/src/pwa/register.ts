import type { BeforeInstallPromptEvent } from './pwa-store';
import { isStandalone, usePwa } from './pwa-store';

let applying = false;

/**
 * Registers /sw.js (production builds only) and keeps the PWA store up to date: connection status, a waiting update,
 * and the install prompt. New versions never take over a page by themselves; the person chooses when to reload.
 */
export function startPwa(): void {
  window.addEventListener('online', () => usePwa.setState({ online: true }));
  window.addEventListener('offline', () => usePwa.setState({ online: false }));
  window.addEventListener('beforeinstallprompt', (e) => {
    e.preventDefault(); // offered from the account menu / settings instead of the browser's mini-bar
    usePwa.setState({ installPrompt: e as BeforeInstallPromptEvent });
  });
  window.addEventListener('appinstalled', () => usePwa.setState({ installPrompt: null, installed: true }));
  window.matchMedia?.('(display-mode: standalone)').addEventListener?.('change', () => usePwa.setState({ installed: isStandalone() }));

  // A route chunk from an older deploy is gone: switch to the new version instead of showing an error.
  window.addEventListener('vite:preloadError', (event) => {
    event.preventDefault();
    void recoverFromMissingChunk();
  });

  if (!import.meta.env.PROD || !('serviceWorker' in navigator)) return;
  navigator.serviceWorker.addEventListener('controllerchange', () => {
    if (applying) window.location.reload();
  });
  window.addEventListener('load', () => {
    navigator.serviceWorker.register('/sw.js', { scope: '/' }).then((registration) => {
      watch(registration.waiting);
      registration.addEventListener('updatefound', () => watch(registration.installing));
      // Long-lived tabs and installed apps check for a new version every hour.
      setInterval(() => registration.update().catch(() => undefined), 60 * 60 * 1000);
    }).catch(() => undefined);
  });
}

function watch(worker: ServiceWorker | null) {
  if (!worker) return;
  const check = () => {
    // "installed" with a controller present = an update (on first install there's no controller yet).
    if (worker.state === 'installed' && navigator.serviceWorker.controller) usePwa.setState({ updateReady: true, waiting: worker });
  };
  check();
  worker.addEventListener('statechange', check);
}

/** Activates the waiting version and reloads once it has taken over. */
export function applyUpdate(): void {
  const waiting = usePwa.getState().waiting;
  if (!waiting) {
    window.location.reload();
    return;
  }
  applying = true;
  waiting.postMessage({ type: 'SKIP_WAITING' });
}

async function recoverFromMissingChunk() {
  const key = 'ss-chunk-reload';
  try {
    if (sessionStorage.getItem(key)) return; // already tried once in this tab
    sessionStorage.setItem(key, '1');
    setTimeout(() => sessionStorage.removeItem(key), 30_000);
  } catch { /* storage blocked */ }
  const registration = 'serviceWorker' in navigator ? await navigator.serviceWorker.getRegistration() : undefined;
  await registration?.update().catch(() => undefined);
  if (registration?.waiting) {
    usePwa.setState({ waiting: registration.waiting });
    applyUpdate();
  } else {
    window.location.reload();
  }
}

import { create } from 'zustand';

/** Chrome/Edge/Samsung Internet: the deferred "install this app" prompt. */
export interface BeforeInstallPromptEvent extends Event {
  prompt(): Promise<void>;
  readonly userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

interface PwaState {
  online: boolean;
  /** A new version has been downloaded and is waiting for a reload. */
  updateReady: boolean;
  waiting: ServiceWorker | null;
  installPrompt: BeforeInstallPromptEvent | null;
  installed: boolean;
}

export const usePwa = create<PwaState>(() => ({
  online: typeof navigator === 'undefined' ? true : navigator.onLine,
  updateReady: false,
  waiting: null,
  installPrompt: null,
  installed: isStandalone(),
}));

export function isStandalone(): boolean {
  if (typeof window === 'undefined') return false;
  return window.matchMedia?.('(display-mode: standalone)').matches || (navigator as Navigator & { standalone?: boolean }).standalone === true;
}

/** iPhone and iPad Safari: no install prompt; people add the app from the Share menu (and need to before push works). */
export function isIos(): boolean {
  if (typeof navigator === 'undefined') return false;
  return /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.userAgent.includes('Macintosh') && navigator.maxTouchPoints > 1);
}

/** Shows the browser's install dialog (when it offered one). */
export async function promptInstall(): Promise<boolean> {
  const prompt = usePwa.getState().installPrompt;
  if (!prompt) return false;
  await prompt.prompt();
  const { outcome } = await prompt.userChoice;
  usePwa.setState({ installPrompt: null });
  return outcome === 'accepted';
}

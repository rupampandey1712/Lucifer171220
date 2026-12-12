import { useEffect, useRef, useState, type RefObject } from 'react';
import { useLocation } from 'react-router';

export const APP_NAME = 'StaySphere';

/** The path that last set its own title; other pages get one from their heading (see RouteAnnouncer). */
let titledPath: string | null = null;

export function setPageTitle(title: string) {
  document.title = `${title} · ${APP_NAME}`;
  titledPath = window.location.pathname;
}

/** Sets the browser tab title (WCAG 2.4.2): "Trips · StaySphere". Screen readers announce it after navigation. */
export function usePageTitle(title: string | undefined) {
  useEffect(() => {
    if (title) setPageTitle(title);
  }, [title]);
}

const FOCUSABLE = [
  'a[href]', 'area[href]', 'button:not([disabled])', 'input:not([disabled]):not([type="hidden"])', 'select:not([disabled])',
  'textarea:not([disabled])', 'iframe', 'audio[controls]', 'video[controls]', '[contenteditable]:not([contenteditable="false"])',
  '[tabindex]:not([tabindex="-1"])',
].join(',');

export function focusableIn(root: HTMLElement): HTMLElement[] {
  return [...root.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((el) => !el.closest('[hidden], [inert], [aria-hidden="true"]'));
}

/**
 * Keeps Tab and Shift+Tab inside a dialog while it's open, and calls onEscape for Escape. Focus moves into the dialog
 * when it opens and goes back to where it was when it closes.
 */
export function useFocusTrap(ref: RefObject<HTMLElement | null>, active: boolean, onEscape?: () => void, initialFocus?: RefObject<HTMLElement | null>) {
  const escape = useRef(onEscape);
  useEffect(() => { escape.current = onEscape; }, [onEscape]);
  useEffect(() => {
    if (!active) return;
    const previous = document.activeElement as HTMLElement | null;
    (initialFocus?.current ?? ref.current)?.focus();
    const onKey = (e: KeyboardEvent) => {
      const root = ref.current;
      if (!root) return;
      if (e.key === 'Escape' && escape.current) {
        e.stopPropagation();
        escape.current();
        return;
      }
      if (e.key !== 'Tab') return;
      const items = focusableIn(root);
      if (items.length === 0) {
        e.preventDefault();
        root.focus();
        return;
      }
      const first = items[0];
      const last = items[items.length - 1];
      const current = document.activeElement;
      if (e.shiftKey && (current === first || current === root || !root.contains(current))) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && (current === last || !root.contains(current))) {
        e.preventDefault();
        first.focus();
      }
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
      if (previous && document.contains(previous)) previous.focus();
    };
  }, [active, ref, initialFocus]);
}

/** Paths whose sub-pages swap content in place (picking a conversation) and shouldn't pull focus to the page heading. */
const SAME_PAGE = [/^\/messages(\/|$)/];

/**
 * Single-page navigation doesn't reload the page, so screen readers don't hear that anything changed. After a route
 * change this announces the new page title and moves focus to the page's main heading (or the main region), so the
 * next Tab starts in the new content rather than on the link that was clicked.
 */
export function RouteAnnouncer() {
  const { pathname } = useLocation();
  const previous = useRef<string | null>(null);
  const [message, setMessage] = useState('');

  useEffect(() => {
    const from = previous.current;
    previous.current = pathname;
    if (from === null || from === pathname) return; // first load: the browser announces the page itself
    if (SAME_PAGE.some((r) => r.test(from) && r.test(pathname))) return;
    // Wait for the new page (lazy routes, title updates) before reading its title and heading.
    let tries = 0;
    let timer = 0;
    const settle = () => {
      const main = document.getElementById('main');
      const heading = main?.querySelector<HTMLElement>('h1');
      if (!heading && tries++ < 15) {
        timer = window.setTimeout(settle, 100);
        return;
      }
      if (titledPath !== pathname && heading?.textContent?.trim()) setPageTitle(heading.textContent.trim());
      titledPath = pathname;
      setMessage(document.title);
      const target = heading ?? main;
      if (!target) return;
      // Don't steal focus from a field the person is already typing in (e.g. autofocus on the new page).
      const active = document.activeElement;
      if (active && active !== document.body && main?.contains(active) && active.matches('input, textarea, select')) return;
      if (!target.hasAttribute('tabindex')) target.setAttribute('tabindex', '-1');
      target.focus({ preventScroll: true });
    };
    timer = window.setTimeout(settle, 50);
    return () => window.clearTimeout(timer);
  }, [pathname]);

  return <div className="sr-only" role="status" aria-live="polite" aria-atomic="true" data-testid="route-announcer">{message}</div>;
}

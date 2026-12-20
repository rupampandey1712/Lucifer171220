import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { api } from '@/api/client';
import type { AuthMethodsDto, ExternalStartResponse, SignInMethodsDto } from '@/api/types';
import { Spinner } from '@/components/ui';
import { useAuthStore } from '@/lib/auth-store';
import { usePageTitle } from '@/lib/a11y';
import { prettyDate } from '@/lib/format';
import { safeReturnTo } from '@/lib/navigation';
import { toast } from '@/lib/toast';

/** Sign-in options this server offers: provider buttons and the Cloudflare Turnstile site key. */
export function useAuthMethods() {
  return useQuery({ queryKey: ['auth', 'methods'], queryFn: () => api<AuthMethodsDto>('/auth/methods', { retryOnUnauthorized: false }), staleTime: 5 * 60_000 });
}

/** What the callback page says for each `error` the API sends back. */
export const externalErrorMessages: Record<string, string> = {
  cancelled: 'Sign-in was cancelled.',
  state: 'That sign-in expired or was started in another browser. Please try again.',
  failed: "We couldn't confirm your sign-in with the provider. Please try again.",
  no_email: "Your account there doesn't share a verified email address. Add one at the provider, or sign up with your email.",
  account_exists: 'An account with this email already exists. Log in with your password, then connect this provider from your account page.',
  already_linked: 'That account is already connected to a different StaySphere account.',
  provider_taken: 'Your StaySphere account is already connected to a different account at this provider.',
  suspended: 'This account is not active. Please contact support.',
  unknown_provider: "That sign-in option isn't available.",
};

const brandIcons: Record<string, React.ReactNode> = {
  google: (
    <svg viewBox="0 0 48 48" className="h-5 w-5" aria-hidden="true">
      <path fill="#FFC107" d="M43.6 20.1H42V20H24v8h11.3C33.7 32.7 29.2 36 24 36c-6.6 0-12-5.4-12-12s5.4-12 12-12c3.1 0 5.8 1.2 7.9 3.1l5.7-5.7C34 6.1 29.3 4 24 4 12.9 4 4 12.9 4 24s8.9 20 20 20 20-8.9 20-20c0-1.3-.1-2.6-.4-3.9z" />
      <path fill="#FF3D00" d="m6.3 14.7 6.6 4.8C14.7 15.1 19 12 24 12c3.1 0 5.8 1.2 7.9 3.1l5.7-5.7C34 6.1 29.3 4 24 4 16.3 4 9.7 8.3 6.3 14.7z" />
      <path fill="#4CAF50" d="M24 44c5.2 0 9.9-2 13.4-5.2l-6.2-5.2C29.2 35.1 26.7 36 24 36c-5.2 0-9.6-3.3-11.3-8l-6.5 5C9.5 39.6 16.2 44 24 44z" />
      <path fill="#1976D2" d="M43.6 20.1H42V20H24v8h11.3c-.8 2.2-2.2 4.2-4.1 5.6l6.2 5.2C37 39.2 44 34 44 24c0-1.3-.1-2.6-.4-3.9z" />
    </svg>
  ),
  microsoft: (
    <svg viewBox="0 0 21 21" className="h-5 w-5" aria-hidden="true">
      <rect x="1" y="1" width="9" height="9" fill="#f25022" /><rect x="11" y="1" width="9" height="9" fill="#7fba00" />
      <rect x="1" y="11" width="9" height="9" fill="#00a4ef" /><rect x="11" y="11" width="9" height="9" fill="#ffb900" />
    </svg>
  ),
  github: (
    <svg viewBox="0 0 16 16" className="h-5 w-5" aria-hidden="true" fill="currentColor">
      <path d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27s1.36.09 2 .27c1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.01 8.01 0 0 0 16 8c0-4.42-3.58-8-8-8z" />
    </svg>
  ),
};

/** Asks the API for the provider's sign-in page (the API sets a short-lived state cookie) and goes there. */
async function goToProvider(provider: string, returnTo: string, link: boolean) {
  const { url } = await api<ExternalStartResponse>(`/auth/external/${provider}/${link ? 'link' : 'start'}`, {
    method: 'POST',
    body: { returnTo },
    headers: { 'X-Requested-With': 'staysphere' },
    retryOnUnauthorized: link,
  });
  window.location.assign(url);
}

/** "Continue with Google / Microsoft / GitHub". Renders nothing when no provider is configured. */
export function ExternalSignInButtons({ returnTo }: { returnTo: string }) {
  const methods = useAuthMethods();
  const [busy, setBusy] = useState<string | null>(null);
  const providers = methods.data?.providers ?? [];
  if (providers.length === 0) return null;

  const start = async (key: string) => {
    setBusy(key);
    try {
      await goToProvider(key, returnTo, false);
    } catch (e) {
      toast.error((e as Error).message);
      setBusy(null);
    }
  };

  return (
    <div className="mb-6">
      <div className="space-y-2">
        {providers.map((p) => (
          <button key={p.key} type="button" className="btn-secondary w-full justify-center" disabled={busy !== null} onClick={() => start(p.key)}>
            {busy === p.key ? <Spinner className="h-5 w-5" /> : brandIcons[p.key]}
            Continue with {p.displayName}
          </button>
        ))}
      </div>
      <div className="mt-6 flex items-center gap-3 text-xs uppercase tracking-wide text-slate-500" aria-hidden="true">
        <span className="h-px flex-1 bg-slate-200" /> or use your email <span className="h-px flex-1 bg-slate-200" />
      </div>
    </div>
  );
}

interface TurnstileApi {
  render: (el: HTMLElement, options: Record<string, unknown>) => string;
  reset: (id: string) => void;
  remove: (id: string) => void;
}
declare global {
  interface Window { turnstile?: TurnstileApi }
}

const TURNSTILE_SRC = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';
let turnstileScript: Promise<TurnstileApi> | null = null;

function loadTurnstile(): Promise<TurnstileApi> {
  turnstileScript ??= new Promise((resolve, reject) => {
    if (window.turnstile) return resolve(window.turnstile);
    const script = Object.assign(document.createElement('script'), { src: TURNSTILE_SRC, async: true, defer: true });
    script.onload = () => (window.turnstile ? resolve(window.turnstile) : reject(new Error('Turnstile failed to load')));
    script.onerror = () => { turnstileScript = null; reject(new Error('Turnstile failed to load')); };
    document.head.appendChild(script);
  });
  return turnstileScript;
}

/**
 * Cloudflare Turnstile bot check for a form. `headers` goes on the request; call `reset` after each attempt because a
 * token works once. When the server has no Turnstile keys, `ready` is true and nothing is rendered.
 */
export function useHumanCheck(action: 'login' | 'register' | 'forgot_password') {
  const methods = useAuthMethods();
  const siteKey = methods.data?.turnstileSiteKey ?? null;
  const container = useRef<HTMLDivElement>(null);
  const widget = useRef<string | null>(null);
  const [token, setToken] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    if (!siteKey || !container.current) return;
    let cancelled = false;
    loadTurnstile().then((turnstile) => {
      if (cancelled || !container.current) return;
      widget.current = turnstile.render(container.current, {
        sitekey: siteKey,
        action,
        appearance: 'interaction-only',
        callback: (t: string) => { setToken(t); setFailed(false); },
        'expired-callback': () => setToken(null),
        'error-callback': () => setFailed(true),
      });
    }).catch(() => setFailed(true));
    return () => {
      cancelled = true;
      if (widget.current) window.turnstile?.remove(widget.current);
      widget.current = null;
    };
  }, [siteKey, action]);

  const reset = useCallback(() => {
    setToken(null);
    if (widget.current) window.turnstile?.reset(widget.current);
  }, []);

  const element = siteKey ? (
    <div>
      <div ref={container} />
      {failed && <p role="alert" className="mt-1 text-xs text-red-700">The security check couldn't load. Check your connection or disable content blockers, then reload.</p>}
    </div>
  ) : null;

  return {
    element,
    ready: !siteKey || !!token,
    headers: token ? { 'X-Turnstile-Token': token } : ({} as Record<string, string>),
    reset,
  };
}

/** Where the API sends the browser after the provider. The session cookie is already set; app start-up has refreshed it. */
export function AuthCallbackPage() {
  usePageTitle('Signing you in');
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const user = useAuthStore((s) => s.user);
  const initialized = useAuthStore((s) => s.initialized);
  const error = params.get('error');
  const linked = params.get('linked');
  const returnTo = safeReturnTo(params.get('returnTo'));

  useEffect(() => {
    if (error || !initialized) return;
    if (linked) {
      toast.success('Account connected. You can now sign in with it.');
      navigate(returnTo, { replace: true });
    } else if (user) {
      toast.success(`Welcome, ${user.displayName}!`);
      navigate(returnTo, { replace: true });
    }
  }, [error, initialized, linked, user, navigate, returnTo]);

  if (error || (initialized && !user && !linked)) {
    return (
      <div className="container-page flex min-h-[60vh] max-w-md flex-col items-center justify-center text-center">
        <h1 className="text-2xl font-bold">We couldn't sign you in</h1>
        <p role="alert" className="mt-3 text-slate-700">{(error && externalErrorMessages[error]) ?? 'Something went wrong. Please try again.'}</p>
        {error === 'already_linked' || error === 'provider_taken'
          ? <Link to="/profile" className="btn-primary mt-6">Back to your account</Link>
          : <Link to="/login" className="btn-primary mt-6">Back to log in</Link>}
      </div>
    );
  }
  return (
    <div className="flex min-h-[60vh] items-center justify-center" role="status">
      <Spinner className="h-8 w-8" /><span className="sr-only">Signing you in…</span>
    </div>
  );
}

/** Account page: providers this account can sign in with, plus connect / disconnect. */
export function SignInMethods() {
  const qc = useQueryClient();
  const methods = useQuery({ queryKey: ['me', 'sign-in-methods'], queryFn: () => api<SignInMethodsDto>('/auth/external/logins') });
  const [connecting, setConnecting] = useState<string | null>(null);
  const unlink = useMutation({
    mutationFn: (provider: string) => api(`/auth/external/logins/${provider}`, { method: 'DELETE' }),
    onSuccess: () => { void qc.invalidateQueries({ queryKey: ['me', 'sign-in-methods'] }); toast.success('Disconnected'); },
    onError: (e) => toast.error((e as Error).message),
  });

  const connect = async (provider: string) => {
    setConnecting(provider);
    try {
      await goToProvider(provider, '/profile', true);
    } catch (e) {
      toast.error((e as Error).message);
      setConnecting(null);
    }
  };

  if (methods.isPending) return <p className="text-sm text-slate-500">Loading sign-in methods…</p>;
  if (methods.isError) return <p className="text-sm text-red-700" role="alert">Couldn't load your sign-in methods.</p>;
  const { linked, available, hasPassword } = methods.data;

  return (
    <div>
      {linked.length === 0 && available.length === 0 && <p className="text-sm text-slate-500">You sign in with your email and password.</p>}
      {linked.length > 0 && (
        <ul className="mb-4 divide-y divide-slate-100">
          {linked.map((l) => (
            <li key={l.provider} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div className="flex items-center gap-3">
                {brandIcons[l.provider]}
                <div>
                  <p className="font-medium">{l.displayName}</p>
                  <p className="text-xs text-slate-500">{l.email ?? 'Connected'} · since {prettyDate(l.linkedAt)}</p>
                </div>
              </div>
              <button className="btn-ghost text-sm" disabled={unlink.isPending} onClick={() => unlink.mutate(l.provider)} aria-label={`Disconnect ${l.displayName}`}>Disconnect</button>
            </li>
          ))}
        </ul>
      )}
      {available.length > 0 && (
        <div className="flex flex-wrap gap-2">
          {available.map((p) => (
            <button key={p.key} className="btn-secondary" disabled={connecting !== null} onClick={() => connect(p.key)}>
              {connecting === p.key ? <Spinner className="h-5 w-5" /> : brandIcons[p.key]} Connect {p.displayName}
            </button>
          ))}
        </div>
      )}
      {!hasPassword && (
        <p className="mt-4 text-sm text-slate-600">
          You don't have a password yet. To add one, use <Link to="/forgot-password" className="font-semibold text-brand-700">Forgot password</Link> with your email.
        </p>
      )}
    </div>
  );
}

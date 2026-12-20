import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { AuthCallbackPage, ExternalSignInButtons, SignInMethods } from './ExternalSignIn';
import { LoginPage } from './AuthPages';
import type { AuthMethodsDto, SignInMethodsDto } from '@/api/types';
import { useAuthStore } from '@/lib/auth-store';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const methods: AuthMethodsDto = {
  providers: [{ key: 'google', displayName: 'Google' }, { key: 'github', displayName: 'GitHub' }],
  turnstileSiteKey: null,
};

describe('external sign-in', () => {
  const assign = vi.fn();
  beforeEach(() => {
    vi.stubGlobal('location', { ...window.location, assign });
    useAuthStore.setState({ user: null, accessToken: null, initialized: false });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    assign.mockReset();
  });

  it('offers each configured provider and goes to its sign-in page', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) =>
      String(url).endsWith('/auth/methods') ? json(methods) : json({ url: 'https://accounts.google.com/o/oauth2/v2/auth?state=x' }));
    renderWithProviders(<ExternalSignInButtons returnTo="/trips" />);

    await userEvent.click(await screen.findByRole('button', { name: 'Continue with Google' }));

    await waitFor(() => expect(assign).toHaveBeenCalledWith('https://accounts.google.com/o/oauth2/v2/auth?state=x'));
    const [url, init] = fetchSpy.mock.calls.find(([u]) => String(u).includes('/start'))!;
    expect(String(url)).toBe('/api/v1/auth/external/google/start');
    expect(JSON.parse(String(init!.body))).toEqual({ returnTo: '/trips' });
    expect((init!.headers as Record<string, string>)['X-Requested-With']).toBe('staysphere');
    expect(screen.getByRole('button', { name: 'Continue with GitHub' })).toBeInTheDocument();
  });

  it('shows no buttons when the server has no providers', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ providers: [], turnstileSiteKey: null }));
    renderWithProviders(<LoginPage />, '/login');
    expect(await screen.findByRole('button', { name: 'Log in' })).toBeEnabled();
    expect(screen.queryByText(/Continue with/)).not.toBeInTheDocument();
  });

  it('explains why a provider sign-in failed', async () => {
    useAuthStore.setState({ initialized: true });
    renderWithProviders(<AuthCallbackPage />, '/auth/callback?returnTo=%2F&error=account_exists');
    expect(screen.getByRole('alert')).toHaveTextContent('An account with this email already exists');
    expect(screen.getByRole('link', { name: 'Back to log in' })).toHaveAttribute('href', '/login');
  });

  it('lists connected providers and warns when there is no password', async () => {
    const data: SignInMethodsDto = {
      hasPassword: false,
      linked: [{ provider: 'google', displayName: 'Google', email: 'gita@gmail.com', linkedAt: '2026-12-01T10:00:00Z', lastUsedAt: null }],
      available: [{ key: 'github', displayName: 'GitHub' }],
    };
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'DELETE' ? json({ title: 'This is your only way to sign in.', code: 'external.last_method' }, 409) : json(data));
    renderWithProviders(<SignInMethods />);

    expect(await screen.findByText(/gita@gmail.com/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Connect GitHub/ })).toBeInTheDocument();
    expect(screen.getByText(/You don't have a password yet/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Disconnect Google' }));
    await waitFor(() => expect(fetchSpy.mock.calls.some(([u, i]) => String(u).endsWith('/auth/external/logins/google') && i?.method === 'DELETE')).toBe(true));
  });
});

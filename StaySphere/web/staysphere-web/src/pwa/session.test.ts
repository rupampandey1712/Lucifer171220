import type { AuthResponse, UserDto } from '@/api/types';
import { useAuthStore } from '@/lib/auth-store';
import { savedUser, watchSession } from './session';

const user = (id: string) => ({ id, displayName: `User ${id}`, email: `${id}@example.com`, roles: ['Guest'] }) as unknown as UserDto;

describe('offline session', () => {
  const deleted: string[] = [];
  beforeEach(() => {
    deleted.length = 0;
    localStorage.clear();
    vi.stubGlobal('caches', { delete: vi.fn(async (name: string) => { deleted.push(name); return true; }) });
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    useAuthStore.setState({ user: null, accessToken: null });
  });

  it('remembers who signed in (never the token) and forgets everything on sign-out', async () => {
    const stop = watchSession();
    useAuthStore.getState().setSession({ user: user('a'), accessToken: 'secret-token' } as AuthResponse);
    expect(savedUser()?.id).toBe('a');
    expect(localStorage.getItem('ss-offline-user')).not.toContain('secret-token');

    useAuthStore.getState().clear();
    await vi.waitFor(() => expect(deleted).toContain('ss-private'));
    expect(savedUser()).toBeNull();
    stop();
  });

  it('switching accounts clears the previous person’s saved data', async () => {
    const stop = watchSession();
    useAuthStore.getState().setSession({ user: user('a'), accessToken: 't1' } as AuthResponse);
    useAuthStore.getState().setSession({ user: user('b'), accessToken: 't2' } as AuthResponse);
    await vi.waitFor(() => expect(deleted).toContain('ss-private'));
    expect(savedUser()?.id).toBe('b');
    stop();
  });

  it('an offline-restored session (no token) is not re-saved', () => {
    const stop = watchSession();
    useAuthStore.getState().setUser(user('c'));
    expect(savedUser()).toBeNull();
    stop();
  });
});

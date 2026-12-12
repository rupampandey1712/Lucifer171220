import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useAuthStore } from '@/lib/auth-store';
import { renderWithProviders } from '@/test/utils';
import { ConnectionBanner, DeviceSettings } from './PwaUi';
import { usePwa } from './pwa-store';
import { base64UrlToBytes, deviceLabel } from './push';

const KEY = 'BP7sUUEeBT6tz9cOJm-YN4IxDQarSxV8A-zyIXuVS_knVmfNRa-YYAF5BkDy84ulVU_TUBuRgQqgZzhO2HbXayE';
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('connection banner', () => {
  afterEach(() => usePwa.setState({ online: true, updateReady: false, waiting: null }));

  it('says when the device is offline and when a new version is ready', async () => {
    usePwa.setState({ online: false });
    const { rerender } = renderWithProviders(<ConnectionBanner />);
    expect(screen.getByRole('status')).toHaveTextContent("You're offline");

    usePwa.setState({ online: true, updateReady: true });
    rerender(<ConnectionBanner />);
    expect(screen.queryByText(/offline/)).not.toBeInTheDocument();
    expect(screen.getByText('A new version of StaySphere is ready.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });
});

describe('device settings', () => {
  let subscription: { endpoint: string; options: { applicationServerKey: ArrayBuffer }; toJSON: () => object; unsubscribe: ReturnType<typeof vi.fn> } | null;

  beforeEach(() => {
    subscription = null;
    useAuthStore.setState({ user: { id: 'u1' } as never, accessToken: 't' });
    const pushManager = {
      getSubscription: vi.fn(async () => subscription),
      subscribe: vi.fn(async ({ applicationServerKey }: { applicationServerKey: Uint8Array<ArrayBuffer> }) => {
        subscription = {
          endpoint: 'https://fcm.googleapis.com/fcm/send/device-1',
          options: { applicationServerKey: applicationServerKey.buffer },
          toJSON: () => ({ keys: { p256dh: 'p-key', auth: 'a-key' } }),
          unsubscribe: vi.fn(async () => { subscription = null; return true; }),
        };
        return subscription;
      }),
    };
    const registration = { pushManager };
    vi.stubGlobal('navigator', Object.create(navigator, {
      serviceWorker: { value: { ready: Promise.resolve(registration), getRegistration: async () => registration } },
      userAgent: { value: 'Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/130.0 Mobile Safari/537.36' },
    }));
    vi.stubGlobal('PushManager', function PushManager() {});
    const notification = Object.assign(function Notification() {}, { permission: 'default' });
    vi.stubGlobal('Notification', Object.assign(notification, { requestPermission: vi.fn(async () => (notification.permission = 'granted')) }));
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    useAuthStore.setState({ user: null, accessToken: null });
  });

  it('turns push notifications on and off for this device', async () => {
    const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => {
      const url = String(input);
      if (url.endsWith('/push')) return json({ enabled: true, publicKey: KEY });
      return new Response(null, { status: 204 });
    });
    renderWithProviders(<DeviceSettings />);

    await userEvent.click(await screen.findByRole('button', { name: 'Turn on notifications' }));
    await screen.findByRole('button', { name: 'Turn off notifications' });
    const put = fetch.mock.calls.find(([, init]) => init?.method === 'PUT')!;
    expect(put[0]).toBe('/api/v1/me/push-subscriptions');
    expect(JSON.parse(String(put[1]!.body))).toEqual({
      endpoint: 'https://fcm.googleapis.com/fcm/send/device-1', p256dh: 'p-key', auth: 'a-key', device: 'Chrome on Android',
    });

    const sub = subscription!;
    await userEvent.click(screen.getByRole('button', { name: 'Turn off notifications' }));
    await screen.findByRole('button', { name: 'Turn on notifications' });
    expect(fetch.mock.calls.some(([, init]) => init?.method === 'DELETE')).toBe(true);
    expect(sub.unsubscribe).toHaveBeenCalled();
  });

  it('explains when notifications are blocked or not set up', async () => {
    (Notification as unknown as { permission: string }).permission = 'denied';
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ enabled: true, publicKey: KEY }));
    const { unmount } = renderWithProviders(<DeviceSettings />);
    expect(await screen.findByText(/Notifications are blocked for StaySphere/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /notifications/ })).not.toBeInTheDocument();
    unmount();

    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ enabled: false, publicKey: null }));
    renderWithProviders(<DeviceSettings />);
    expect(await screen.findByText(/aren’t available right now/)).toBeInTheDocument();
  });

  it('removes data saved for offline use', async () => {
    const deleted: string[] = [];
    vi.stubGlobal('caches', { delete: vi.fn(async (name: string) => { deleted.push(name); return true; }) });
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ enabled: false, publicKey: null }));
    renderWithProviders(<DeviceSettings />);
    await userEvent.click(screen.getByRole('button', { name: 'Remove saved data' }));
    await waitFor(() => expect(deleted).toEqual(['ss-private', 'ss-public', 'ss-media']));
  });
});

describe('push helpers', () => {
  it('names devices people recognise', () => {
    expect(deviceLabel('Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Version/18.0 Mobile/15E148 Safari/604.1')).toBe('Safari on iPhone');
    expect(deviceLabel('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0 Safari/537.36 Edg/130.0')).toBe('Edge on Windows');
    expect(deviceLabel('Mozilla/5.0 (Macintosh; Intel Mac OS X 14.5; rv:132.0) Gecko/20100101 Firefox/132.0')).toBe('Firefox on Mac');
  });

  it('decodes the server key', () => {
    const bytes = base64UrlToBytes(KEY);
    expect(bytes.length).toBe(65);
    expect(bytes[0]).toBe(4);
  });
});

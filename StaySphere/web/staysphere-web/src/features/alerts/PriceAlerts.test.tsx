import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { dropPercent, PriceAlertsPage, WatchPriceButton } from './PriceAlerts';
import type { PriceAlert, UserDto } from '@/api/types';
import { useAuthStore } from '@/lib/auth-store';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const alert: PriceAlert = {
  id: 'a1', propertyId: 'p1', propertyTitle: 'Sunny flat', propertyImageUrl: null, city: 'Lisbon', checkIn: '2099-06-01', checkOut: '2099-06-04',
  guests: 2, currency: 'EUR', baselineTotal: 500, currentTotal: 440, lowestTotal: 440, targetTotal: null, available: true, status: 'Active',
  lastCheckedAt: '2026-12-11T10:00:00Z', createdAt: '2026-12-01T10:00:00Z',
};

describe('price alerts', () => {
  beforeEach(() => useAuthStore.setState({ user: { id: 'u1', displayName: 'Guest' } as UserDto }));
  afterEach(() => { vi.restoreAllMocks(); useAuthStore.setState({ user: null }); });

  it('computes the drop against the price when watching started', () => {
    expect(dropPercent({ baselineTotal: 500, currentTotal: 440 })).toBe(12);
    expect(dropPercent({ baselineTotal: 500, currentTotal: 520 })).toBe(0);
  });

  it('watches the chosen dates with an optional target', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) => init?.method === 'POST' ? json(alert) : json([]));
    renderWithProviders(<WatchPriceButton propertyId="p1" checkIn="2099-06-01" checkOut="2099-06-04" guests={2} total={500} currency="EUR" />);

    await userEvent.click(await screen.findByRole('button', { name: /Watch price for these dates/ }));
    await userEvent.type(screen.getByLabelText(/Also tell me when it's below/), '450');
    await userEvent.click(screen.getByRole('button', { name: 'Watch price' }));

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(([, i]) => i?.method === 'POST');
      expect(JSON.parse(String(call![1]!.body))).toEqual({ propertyId: 'p1', checkIn: '2099-06-01', checkOut: '2099-06-04', guests: 2, targetTotal: 450 });
    });
  });

  it('shows that the dates are watched and stops watching in one click', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'DELETE' ? new Response(null, { status: 204 }) : json([alert]));
    renderWithProviders(<WatchPriceButton propertyId="p1" checkIn="2099-06-01" checkOut="2099-06-04" guests={2} total={440} currency="EUR" />);

    await userEvent.click(await screen.findByRole('button', { name: /Watching the price/ }));
    await waitFor(() => expect(fetchSpy.mock.calls.some(([u, i]) => i?.method === 'DELETE' && String(u).includes('/price-alerts/a1'))).toBe(true));
  });

  it('lists alerts with the current price, the drop and a link back to the dates', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json([alert, { ...alert, id: 'a2', propertyTitle: 'Old cabin', status: 'Ended' }]));
    renderWithProviders(<PriceAlertsPage />);

    expect(await screen.findByText('12% lower')).toBeInTheDocument();
    expect(screen.getByText('No longer bookable')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Sunny flat' })).toHaveAttribute('href', '/property/p1?checkIn=2099-06-01&checkOut=2099-06-04&guests=2');
  });

  it('has a helpful empty state', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json([]));
    renderWithProviders(<PriceAlertsPage />);
    expect(await screen.findByText('No price alerts yet')).toBeInTheDocument();
  });
});

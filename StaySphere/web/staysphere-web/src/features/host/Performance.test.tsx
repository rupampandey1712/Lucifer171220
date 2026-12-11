import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { HostPerformancePage } from './Performance';
import type { HostPerformance, PerformanceKpis } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const kpis = (k: Partial<PerformanceKpis>): PerformanceKpis => ({
  revenue: 0, bookedNights: 0, availableNights: 30, occupancy: 0, averageDailyRate: 0, revPar: 0, bookings: 0, views: 0, priceChecks: 0,
  conversion: 0, averageLeadDays: 0, averageStayNights: 0, cancellationRate: 0, ...k,
});
const report = (r: Partial<HostPerformance> = {}): HostPerformance => ({
  days: 30, from: '2030-03-02', to: '2030-03-31', currency: 'USD', propertyId: null,
  current: kpis({ revenue: 2400, bookedNights: 18, occupancy: 0.6, averageDailyRate: 120, revPar: 72, bookings: 4, views: 200, priceChecks: 40, conversion: 0.02, averageLeadDays: 12.5, averageStayNights: 4.5, cancellationRate: 0.25 }),
  previous: kpis({ revenue: 2000, occupancy: 0.5, averageDailyRate: 125, revPar: 60, bookings: 4, views: 0, conversion: 0, cancellationRate: 0 }),
  bucketDays: 1, series: [{ date: '2030-03-30', views: 5, bookedNights: 1, revenue: 120 }, { date: '2030-03-31', views: 7, bookedNights: 0, revenue: 0 }],
  responsiveness: { inquiries: 6, responseRate: 0.833, medianResponseMinutes: 95, requests: 2, acceptanceRate: null },
  reviews: { count: 3, overall: 4.7, cleanliness: 4.2, accuracy: 4.9, communication: 5, location: 4.8, checkIn: 4.9, value: 4.6 },
  nightsBookedNext30Days: 9, revenueNext30Days: 1080,
  listings: [
    { propertyId: 'p1', title: 'Sea view flat', status: 'Published', views: 150, priceChecks: 30, bookings: 3, conversion: 0.02, occupancy: 0.7, averageDailyRate: 130, revenue: 2000, rating: 4.8, reviewCount: 12, market: { comparables: 5, averageDailyRate: 110, occupancy: 0.65, rating: 4.6 } },
    { propertyId: 'p2', title: '=Garden room', status: 'Published', views: 50, priceChecks: 10, bookings: 1, conversion: 0.02, occupancy: 0.5, averageDailyRate: 90, revenue: 400, rating: 0, reviewCount: 0 },
  ],
  tips: [{ code: 'empty_calendar', title: 'Your next 30 days are mostly open', detail: '9 nights are booked across 2 listings.', propertyId: null, link: '/host/promotions' }],
  ...r,
});

describe('host performance', () => {
  afterEach(() => vi.restoreAllMocks());

  it('shows KPIs against the previous period, tips, funnel, responsiveness and reviews', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json(report()));
    renderWithProviders(<HostPerformancePage />);

    const revenue = await screen.findByRole('group', { name: 'Revenue' });
    expect(revenue).toHaveTextContent('$2,400');
    expect(revenue).toHaveTextContent('up20%');
    expect(screen.getByRole('group', { name: 'Occupancy' })).toHaveTextContent('up10.0 pts');
    expect(screen.getByRole('group', { name: 'Avg nightly rate' })).toHaveTextContent('down4%');
    expect(screen.getByRole('group', { name: 'Views' })).toHaveTextContent('new this period');
    expect(screen.getByRole('group', { name: 'Bookings' })).toHaveTextContent('no change');
    // A higher cancellation rate is bad news, so it's shown in red.
    expect(within(screen.getByRole('group', { name: 'Cancellation rate' })).getByText(/25\.0 pts/)).toHaveClass('text-red-600');

    const tips = screen.getByRole('region', { name: 'Suggestions' });
    expect(within(tips).getByText('Your next 30 days are mostly open')).toBeInTheDocument();
    expect(within(tips).getByRole('link', { name: 'Take a look' })).toHaveAttribute('href', '/host/promotions');

    const funnel = screen.getByRole('region', { name: 'Booking funnel' });
    expect(funnel).toHaveTextContent('Checked a price40(20.0%)');
    expect(screen.getByRole('region', { name: 'Responsiveness' })).toHaveTextContent('83%');
    expect(screen.getByRole('region', { name: 'Responsiveness' })).toHaveTextContent('2 h');
    expect(screen.getByRole('region', { name: 'Review scores' })).toHaveTextContent('Cleanliness4.2');
    expect(screen.getByRole('region', { name: 'On the books' })).toHaveTextContent('9 nights booked');
    expect(screen.getByText('market 65%')).toBeInTheDocument();
  });

  it('switches period and listing', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => json(report()));
    renderWithProviders(<HostPerformancePage />);
    await screen.findByRole('group', { name: 'Revenue' });

    await userEvent.click(screen.getByRole('button', { name: '12 months' }));
    await waitFor(() => expect(fetchSpy.mock.calls.some(([u]) => String(u).includes('days=365'))).toBe(true));
    await userEvent.selectOptions(screen.getByLabelText('Listing'), 'p2');
    await waitFor(() => expect(fetchSpy.mock.calls.some(([u]) => String(u).includes('propertyId=p2'))).toBe(true));
  });

  it('exports the listings as CSV with formula-looking titles neutralised', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json(report()));
    let blob: Blob | undefined;
    URL.createObjectURL = vi.fn((b: Blob) => { blob = b; return 'blob:csv'; });
    URL.revokeObjectURL = vi.fn();
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    renderWithProviders(<HostPerformancePage />);

    await userEvent.click(await screen.findByRole('button', { name: /Export CSV/ }));

    expect(click).toHaveBeenCalled();
    const text = await blob!.text();
    expect(text.split('\r\n')).toHaveLength(3);
    expect(text).toContain('"Sea view flat","Published","150"');
    expect(text).toContain(`"'=Garden room"`);
  });

  it('shows an empty state without listings and an error state on failure', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(json(report({ listings: [], tips: [] })));
    const { unmount } = renderWithProviders(<HostPerformancePage />);
    expect(await screen.findByText('No listings yet')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Create a listing/ })).toHaveAttribute('href', '/host/properties/new');
    unmount();

    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ title: 'Server error', status: 500 }, 500));
    renderWithProviders(<HostPerformancePage />);
    expect(await screen.findByRole('button', { name: /try again/i })).toBeInTheDocument();
  });
});

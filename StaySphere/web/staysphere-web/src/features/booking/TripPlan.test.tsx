import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { TripPlanSection } from './TripPlan';
import type { TripPlan } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const plan: TripPlan = {
  reservationId: 'r1', city: 'Lisbon', engine: 'Rules', generatedAt: '2026-12-06T09:00:00Z', truncated: false,
  days: [
    { date: '2027-06-01', title: 'Arrival', weather: 'Sunny, 18–25°C', items: [{ when: 'From 15:00', text: 'Check in at Sunny flat and settle in' }] },
    { date: '2027-06-02', title: 'Day 2 in Lisbon', weather: null, items: [
      { when: 'Morning', text: 'Tile painting class: bookable on StaySphere', experienceId: 'e1', slotId: 's1', experienceTitle: 'Tile painting class',
        startsAt: '2027-06-02T10:00:00Z', pricePerGuest: 40, currency: 'EUR' },
      { when: 'Evening', text: 'Sunset drinks somewhere with a view' },
    ] },
  ],
};
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('TripPlanSection', () => {
  afterEach(() => vi.restoreAllMocks());

  it('shows the days and books an experience for the stay\'s guests', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) => String(input).includes('/bookings')
      ? json({ id: 'b1', experienceTitle: 'Tile painting class', total: 80, currency: 'EUR' }, 201) : json(plan));
    renderWithProviders(<TripPlanSection reservationId="r1" guests={2} />);

    expect(await screen.findByText('Your trip plan')).toBeInTheDocument();
    expect(screen.getByText('Sunny, 18–25°C')).toBeInTheDocument();
    expect(screen.getByText('Sunset drinks somewhere with a view')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Book for 2' }));

    expect(await screen.findByText('Booked')).toBeInTheDocument();
    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(([u]) => String(u).includes('/experiences/e1/bookings'));
      expect(JSON.parse(String(call![1]!.body))).toEqual({ slotId: 's1', guests: 2 });
    });
  });

  it('stays hidden for trips that cannot have a plan', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ title: 'Trip plans are available for confirmed, upcoming stays.', status: 422 }, 422));
    const { container } = renderWithProviders(<TripPlanSection reservationId="r1" guests={2} />);
    await waitFor(() => expect(container).toBeEmptyDOMElement());
  });
});

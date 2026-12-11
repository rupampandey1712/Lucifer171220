import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { estimateShare, SplitCostSection, SplitSharesPage } from './SplitPayments';
import type { MySplitShare, ReservationDto, SplitPayment } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const reservation = { id: 'r1', status: 'Confirmed', checkOut: '2099-01-04', totalAmount: 100, currency: 'EUR' } as ReservationDto;
const split: SplitPayment = {
  id: 's1', reservationId: 'r1', total: 100, currency: 'EUR', organizerAmount: 33.34, collectedAmount: 33.33, reimbursedAmount: 33.33, canChange: true,
  shares: [
    { id: 'a', email: 'alex@test.local', amount: 33.33, status: 'Paid', paidAt: '2026-12-01T10:00:00Z', reimbursed: true, failureReason: null },
    { id: 'b', email: 'sam@test.local', amount: 33.33, status: 'Invited', paidAt: null, reimbursed: false, failureReason: null },
  ],
};

describe('split payments', () => {
  afterEach(() => vi.restoreAllMocks());

  it('estimates shares like the server: rounded down, organizer covers the rest', () => {
    expect(estimateShare(100, 2)).toBe(33.33);
    expect(estimateShare(90, 1)).toBe(45);
  });

  it('invites friends by email when the trip is not split yet', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'POST' ? json(split) : new Response(null, { status: 204 }));
    renderWithProviders(<SplitCostSection reservation={reservation} />);

    const input = await screen.findByLabelText("Friend's email");
    await userEvent.type(input, 'Alex@Test.local{enter}');
    await userEvent.type(input, 'sam@test.local{enter}');
    expect(screen.getByText(/3 people · about/)).toHaveTextContent('33.33');
    await userEvent.click(screen.getByRole('button', { name: 'Invite 2 friends' }));

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(([, i]) => i?.method === 'POST');
      expect(JSON.parse(String(call![1]!.body))).toEqual({ emails: ['alex@test.local', 'sam@test.local'] });
    });
    expect(await screen.findByText('Your share')).toBeInTheDocument();
  });

  it('shows who paid and lets the organizer withdraw only unpaid invitations', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json(split));
    renderWithProviders(<SplitCostSection reservation={reservation} />);
    expect(await screen.findByText('alex@test.local')).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'Withdraw' })).toHaveLength(1);
  });

  it('lets a friend pay their share with a tokenized card', async () => {
    const share: MySplitShare = {
      shareId: 'b', reservationId: 'r1', propertyTitle: 'Sunny flat', propertyImageUrl: null, city: 'Lisbon', checkIn: '2099-01-01', checkOut: '2099-01-04',
      organizerName: 'Olivia Organizer', amount: 33.33, currency: 'EUR', status: 'Invited', failureReason: null, cardLast4: null, paidAt: null,
    };
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'POST' ? json({ ...share, status: 'Paid' }) : json([share]));
    renderWithProviders(<SplitSharesPage />);

    expect(await screen.findByText('Sunny flat')).toBeInTheDocument();
    expect(screen.getByText(/Olivia asked you for/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Pay/ }));
    await userEvent.click(screen.getAllByRole('button', { name: /Pay/ }).at(-1)!);

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(([, i]) => i?.method === 'POST');
      expect(String(call![0])).toContain('/split-shares/b/pay');
      expect(JSON.parse(String(call![1]!.body))).toEqual({ paymentMethodToken: 'tok_4242' }); // never the card number
    });
  });

  it('has a friendly empty state', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json([]));
    renderWithProviders(<SplitSharesPage />);
    expect(await screen.findByText('Nothing to pay')).toBeInTheDocument();
  });
});

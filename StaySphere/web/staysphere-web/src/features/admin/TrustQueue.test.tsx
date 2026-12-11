import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { AdminTrustPage } from './TrustQueue';
import type { FraudAlert, FraudQueueSummary } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const alert = (a: Partial<FraudAlert>): FraudAlert => ({
  id: 'a1', subjectType: 'Conversation', subjectId: '0f8fad5b-d9cb-469f-a165-70867728950e', userId: 'u1', ruleCode: 'OFF_PLATFORM_PAYMENT', score: 80,
  decision: 'Review', details: 'Asked to pay outside StaySphere (bank transfer): “pay me by bank transfer”', acknowledged: false,
  createdAt: new Date().toISOString(), outcome: 'Pending', userName: 'Rita Host', userEmail: 'rita@example.com', userStatus: 'Active',
  resolvedByName: null, resolvedAt: null, resolutionNote: null, ...a,
});
const summary: FraudQueueSummary = { open: 2, highRisk: 1, resolvedLast7Days: 4, openByRule: [{ ruleCode: 'OFF_PLATFORM_PAYMENT', count: 1 }, { ruleCode: 'DUPLICATE_LISTING_PHOTO', count: 1 }] };
const page = (items: FraudAlert[]) => json({ items, page: 1, pageSize: 20, totalCount: items.length });

describe('trust & safety queue', () => {
  afterEach(() => vi.restoreAllMocks());

  it('lists open alerts in plain language and suspends a user on confirmation', async () => {
    const listing = alert({ id: 'a2', subjectType: 'Property', ruleCode: 'DUPLICATE_LISTING_PHOTO', score: 60, details: 'A new photo matches one on another host listing.' });
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
      const u = String(url);
      if (init?.method === 'POST') return json(alert({ outcome: 'Confirmed', acknowledged: true, userStatus: 'Suspended' }));
      if (u.includes('/summary')) return json(summary);
      return page([alert({}), listing]);
    });
    renderWithProviders(<AdminTrustPage />);

    const card = await screen.findByRole('listitem', { name: 'Off-platform payment request' });
    expect(within(card).getByText('Risk 80')).toBeInTheDocument();
    expect(within(card).getByText(/bank transfer/)).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /suspend listing/ })).not.toBeInTheDocument();
    expect(within(screen.getByRole('listitem', { name: 'Copied listing photo' })).getByRole('button', { name: 'Confirm & suspend listing' })).toBeInTheDocument();
    expect(screen.getByLabelText('Queue summary')).toHaveTextContent('2 open');

    await userEvent.type(within(card).getByLabelText(/Review note/), 'Scam attempt');
    await userEvent.click(within(card).getByRole('button', { name: 'Confirm & suspend user' }));

    await waitFor(() => expect(fetchSpy.mock.calls.some(([, i]) => i?.method === 'POST')).toBe(true));
    const [postUrl, postInit] = fetchSpy.mock.calls.find(([, i]) => i?.method === 'POST')!;
    expect(String(postUrl)).toContain('/admin/fraud-alerts/a1/resolve');
    expect(JSON.parse(String(postInit!.body))).toEqual({ outcome: 'Confirmed', note: 'Scam attempt', action: 'suspend_user' });
  });

  it('filters by status and shows the review trail of resolved alerts', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
      const u = String(url);
      if (u.includes('/summary')) return json(summary);
      if (u.includes('status=resolved')) return page([alert({ outcome: 'Dismissed', acknowledged: true, resolvedByName: 'Ada Admin', resolutionNote: 'Guest asked about PayPal, not a scam' })]);
      return page([]);
    });
    renderWithProviders(<AdminTrustPage />);

    expect(await screen.findByText('Nothing to review')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Resolved' }));

    expect(await screen.findByText(/Reviewed by Ada Admin/)).toHaveTextContent('Guest asked about PayPal, not a scam');
    expect(screen.getByText('Dismissed')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Dismiss' })).not.toBeInTheDocument();
    expect(fetchSpy.mock.calls.some(([u]) => String(u).includes('status=resolved'))).toBe(true);
  });

  it('shows an error state when the queue fails to load', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) =>
      String(url).includes('/summary') ? json(summary) : json({ title: 'Server error', status: 500 }, 500));
    renderWithProviders(<AdminTrustPage />);
    expect(await screen.findByRole('button', { name: /try again/i })).toBeInTheDocument();
  });
});

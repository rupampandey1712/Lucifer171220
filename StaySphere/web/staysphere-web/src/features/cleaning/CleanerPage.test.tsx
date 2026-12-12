import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { addDays, format } from 'date-fns';
import { Route, Routes } from 'react-router';
import { CleanerPage } from './CleanerPage';
import type { CleanerJob, CleanerSchedule } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const day = (n: number) => format(addDays(new Date(), n), 'yyyy-MM-dd');
const job = (j: Partial<CleanerJob>): CleanerJob => ({
  id: crypto.randomUUID(), propertyTitle: 'Sea view flat', date: day(0), checkOutTime: '11:00', nextCheckInTime: '15:00', sameDay: false,
  durationMinutes: 150, checklist: [], status: 'Scheduled', currency: 'EUR', ...j,
});

function render(schedule: CleanerSchedule | null) {
  const calls: { url: string; body?: unknown }[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
    const u = String(url);
    if (init?.method === 'POST') {
      calls.push({ url: u, body: init.body ? JSON.parse(String(init.body)) : undefined });
      return json(schedule!.jobs[0]);
    }
    return schedule ? json(schedule) : json({ title: 'Not Found' }, 404);
  });
  renderWithProviders(<Routes><Route path="/cleaning/:token" element={<CleanerPage />} /></Routes>, '/cleaning/tok-maria');
  return calls;
}

describe('cleaner schedule', () => {
  beforeEach(() => localStorage.clear());
  afterEach(() => vi.restoreAllMocks());

  it('shows each job with where, when and what to do, and marks one done', async () => {
    const user = userEvent.setup();
    const calls = render({
      cleanerName: 'Maria', hostName: 'Hana Host', calendarUrl: 'https://app.example/api/v1/cleaning/tok-maria/calendar.ics',
      jobs: [
        job({ id: 'j1', address: 'Rua Nova 1, 1100-001 Lisboa, Portugal', sameDay: true, nextCheckIn: day(0), nextGuests: 2, checklist: ['Fresh linen', 'Bathroom'], pay: 45, hostNote: 'Towels in the hall cupboard' }),
        job({ id: 'j2', date: day(20), propertyTitle: 'Garden studio', nextCheckIn: day(25) }),
        job({ id: 'j3', date: day(-2), status: 'Done', propertyTitle: 'Old town loft' }),
      ],
    });

    expect(await screen.findByRole('heading', { name: 'Hi Maria' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Add to my calendar/ })).toHaveAttribute('href', expect.stringContaining('calendar.ics'));
    const upcoming = screen.getByRole('list', { name: 'Upcoming cleanings' });
    const first = within(upcoming).getAllByRole('listitem')[0];
    expect(within(first).getByText('Today')).toBeInTheDocument();
    expect(within(first).getByText(/done by 15:00 — next guests arrive the same day \(2 guests\) · about 2.5 h/)).toBeInTheDocument();
    expect(within(first).getByRole('link', { name: /Rua Nova 1/ })).toHaveAttribute('href', expect.stringContaining('google.com/maps'));
    expect(within(first).getByText(/Towels in the hall cupboard/)).toBeInTheDocument();
    expect(within(upcoming).getByText('Address shown two weeks before')).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Recently done' })).getByText(/Old town loft/)).toBeInTheDocument();

    await user.click(within(first).getByLabelText('Fresh linen'));
    expect(JSON.parse(localStorage.getItem('staysphere.cleaning.j1')!)).toEqual([0]);

    await user.click(within(first).getByRole('button', { name: /Done/ }));
    await user.type(within(first).getByLabelText(/Anything your host should know/), 'Low on toilet paper');
    await user.click(within(first).getByRole('button', { name: 'Mark as done' }));
    expect(calls).toEqual([{ url: expect.stringContaining('/cleaning/tok-maria/jobs/j1/complete'), body: { note: 'Low on toilet paper' } }]);
    await vi.waitFor(() => expect(within(first).queryByRole('button', { name: 'Mark as done' })).not.toBeInTheDocument());
  });

  it('reports a problem to the host', async () => {
    const user = userEvent.setup();
    const calls = render({ cleanerName: 'Maria', hostName: 'Hana Host', calendarUrl: '/x.ics', jobs: [job({ id: 'j1' })] });
    await user.click(await screen.findByRole('button', { name: /Report a problem/ }));
    await user.type(screen.getByLabelText('What is the problem?'), 'The dishwasher is leaking');
    await user.click(screen.getByRole('button', { name: 'Send to host' }));
    expect(calls[0]).toEqual({ url: expect.stringContaining('/jobs/j1/issue'), body: { note: 'The dishwasher is leaking' } });
  });

  it('says when a link no longer works', async () => {
    render(null);
    expect(await screen.findByText("This link doesn't work any more")).toBeInTheDocument();
  });
});

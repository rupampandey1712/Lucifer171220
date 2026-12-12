import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { addDays, format } from 'date-fns';
import { HostCleaningPage } from './Cleaning';
import type { Cleaner, CleaningSettings, Turnover, TurnoverSchedule } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const day = (n: number) => format(addDays(new Date(), n), 'yyyy-MM-dd');

const maria: Cleaner = { id: 'c1', name: 'Maria Lopes', email: 'maria@example.com', phone: null, isActive: true, link: '/cleaning/tok-maria', upcomingJobs: 2 };
const settings: CleaningSettings = { propertyId: 'p1', propertyTitle: 'Sea view flat', defaultCleanerId: 'c1', durationMinutes: 300, checklist: ['Fresh linen'], pay: 40, currency: 'EUR', checkOutTime: '11:00', checkInTime: '15:00' };
const turnover = (t: Partial<Turnover>): Turnover => ({
  id: crypto.randomUUID(), propertyId: 'p1', propertyTitle: 'Sea view flat', date: day(1), checkOutTime: '11:00', nextCheckInTime: '15:00', sameDay: false,
  tight: false, source: 'StaySphere', status: 'Scheduled', currency: 'EUR', ...t,
});
const schedule = (turnovers: Turnover[], extra: Partial<TurnoverSchedule> = {}): TurnoverSchedule => ({
  from: day(-1), to: day(30), turnovers, unassigned: 0, tight: 0, issues: 0, payThisMonth: [], ...extra,
});

function mockApi(s: TurnoverSchedule, cleaners: Cleaner[] = [maria]) {
  const calls: { method: string; url: string; body?: unknown }[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
    const u = String(url);
    const method = init?.method ?? 'GET';
    calls.push({ method, url: u, body: init?.body ? JSON.parse(String(init.body)) : undefined });
    if (u.includes('/host/cleaning/turnovers/') && method === 'PUT') return json(s.turnovers[0]);
    if (u.includes('/host/cleaning/turnovers')) return json(s);
    if (u.endsWith('/host/cleaning/cleaners') && method === 'POST') return json({ ...maria, id: 'c2', name: 'Tom Reed' });
    if (u.endsWith('/host/cleaning/cleaners')) return json(cleaners);
    if (u.endsWith('/host/cleaning/settings')) return json([settings]);
    return new Response(null, { status: 204 });
  });
  return calls;
}

describe('host cleaning', () => {
  afterEach(() => vi.restoreAllMocks());

  it('groups turnovers by day and flags what needs attention', async () => {
    const user = userEvent.setup();
    const calls = mockApi(schedule([
      turnover({ id: 't1', date: day(0), sameDay: true, nextCheckIn: day(0), nextGuests: 4, windowMinutes: 240, tight: true, guestName: 'Ana', cleanerId: 'c1', cleanerName: 'Maria Lopes', pay: 40 }),
      turnover({ id: 't2', date: day(3), source: 'Airbnb', nextCheckIn: day(6), issueNote: 'The kettle is broken' }),
      turnover({ id: 't3', date: day(-1), status: 'Done', completedBy: 'cleaner', cleanerId: 'c1', cleanerName: 'Maria Lopes' }),
    ], { unassigned: 1, tight: 1, issues: 1, payThisMonth: [{ cleanerId: 'c1', cleanerName: 'Maria Lopes', turnovers: 3, amount: 120, currency: 'EUR' }] }));
    renderWithProviders(<HostCleaningPage />);

    const today = await screen.findByRole('region', { name: 'Today' });
    expect(within(today).getByText(/done by 15:00 — next guests arrive the same day \(4 guests\)/)).toBeInTheDocument();
    expect(within(today).getByText('Tight: 4 h window')).toBeInTheDocument();
    expect(within(today).getByText(/Ana checks out · pay €40.00/)).toBeInTheDocument();

    const later = screen.getByText('Guest from Airbnb').closest('li')!;
    expect(within(later).getByText('Nobody assigned', { selector: 'span' })).toBeInTheDocument();
    expect(within(later).getByRole('alert')).toHaveTextContent('The kettle is broken');
    expect(within(screen.getByRole('region', { name: 'Yesterday' })).getByText('Done by cleaner')).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Pay this month' })).getByText('€120.00')).toBeInTheDocument();

    await user.selectOptions(within(later).getByRole('combobox'), 'c1');
    const put = calls.find((c) => c.method === 'PUT')!;
    expect(put.url).toContain('/host/cleaning/turnovers/t2');
    expect(put.body).toEqual({ cleanerId: 'c1', hostNote: null });
  });

  it('explains how turnovers appear and invites adding a cleaner when there is none', async () => {
    const user = userEvent.setup();
    const calls = mockApi(schedule([]), []);
    renderWithProviders(<HostCleaningPage />);

    expect(await screen.findByText('No cleanings coming up')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Add a cleaner/ }));
    expect(screen.getByRole('tab', { name: /Team/ })).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByText('No cleaners yet')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Name'), 'Tom Reed');
    await user.type(screen.getByLabelText(/Email/), 'tom@example.com');
    await user.click(screen.getByRole('button', { name: /Add to team/ }));
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ name: 'Tom Reed', email: 'tom@example.com', phone: null });
  });

  it('saves a listing’s cleaning settings', async () => {
    const user = userEvent.setup();
    const calls = mockApi(schedule([]));
    renderWithProviders(<HostCleaningPage />);
    await user.click(await screen.findByRole('tab', { name: 'Listing settings' }));

    const form = await screen.findByRole('form', { name: 'Cleaning for Sea view flat' });
    await user.selectOptions(within(form).getByLabelText('A clean takes'), '180');
    await user.clear(within(form).getByLabelText(/Checklist/));
    await user.type(within(form).getByLabelText(/Checklist/), 'Beds{enter}{enter}Bathroom');
    await user.click(within(form).getByRole('button', { name: 'Save' }));
    expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({ defaultCleanerId: 'c1', durationMinutes: 180, pay: 40, checklist: ['Beds', 'Bathroom'] });
  });
});

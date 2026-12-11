import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { CalendarSyncPage } from './CalendarSync';
import type { CalendarImport, CalendarSync } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const airbnb: CalendarImport = {
  id: 'c1', name: 'Airbnb', host: 'www.airbnb.com', status: 'Ok', lastSyncedAt: new Date().toISOString(), lastAttemptAt: new Date().toISOString(),
  lastError: null, eventCount: 2, blockedNights: 5, conflicts: [],
};
const base: CalendarSync = { propertyId: 'p1', exportUrl: 'http://localhost:5173/api/v1/calendar/tok123.ics', exportLastFetchedAt: null, imports: [] };
const render = () => renderWithProviders(<Routes><Route path="/host/properties/:id/calendar-sync" element={<CalendarSyncPage />} /></Routes>, '/host/properties/p1/calendar-sync');

describe('calendar sync', () => {
  afterEach(() => vi.restoreAllMocks());

  it('shows the export link and imports a calendar from another site', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'POST' ? json({ ...base, imports: [airbnb] }) : json(base));
    render();

    expect(await screen.findByLabelText('Your calendar link')).toHaveValue(base.exportUrl);
    expect(screen.getByText('No calendars imported yet')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Name'), 'Airbnb');
    await userEvent.type(screen.getByLabelText('Calendar link (.ics)'), 'https://www.airbnb.com/calendar/ical/1.ics?s=x');
    await userEvent.click(screen.getByRole('button', { name: 'Import' }));

    const list = await screen.findByRole('list', { name: 'Imported calendars' });
    expect(within(list).getByText(/www\.airbnb\.com/)).toHaveTextContent('5 nights blocked');
    const call = fetchSpy.mock.calls.find(([, i]) => i?.method === 'POST');
    expect(String(call![0])).toContain('/host/properties/p1/calendar-sync/imports');
    expect(JSON.parse(String(call![1]!.body))).toEqual({ name: 'Airbnb', url: 'https://www.airbnb.com/calendar/ical/1.ics?s=x' });
  });

  it('warns about possible double bookings and failing calendars', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({
      ...base,
      imports: [
        { ...airbnb, conflicts: [{ start: '2099-06-03', end: '2099-06-05' }] },
        { ...airbnb, id: 'c2', name: 'Vrbo', host: 'www.vrbo.com', status: 'Failing', lastError: 'The calendar site returned an error (HTTP 500).' },
      ],
    }));
    render();

    expect(await screen.findByRole('alert')).toHaveTextContent('Possible double booking');
    expect(screen.getByRole('alert')).toHaveTextContent('3 Jun – 5 Jun 2099');
    expect(screen.getByText('The calendar site returned an error (HTTP 500).')).toBeInTheDocument();
    expect(screen.getByText('Failing')).toBeInTheDocument();
  });

  it('asks before replacing the export link', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'POST' ? json({ ...base, exportUrl: 'http://localhost:5173/api/v1/calendar/new.ics' }) : json(base));
    render();
    await userEvent.click(await screen.findByRole('button', { name: 'Create a new link' }));
    expect(screen.getByText(/current link stops working straight away/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Create new link' }));
    await waitFor(() => expect(screen.getByLabelText('Your calendar link')).toHaveValue('http://localhost:5173/api/v1/calendar/new.ics'));
    expect(String(fetchSpy.mock.calls.find(([, i]) => i?.method === 'POST')![0])).toContain('/export/rotate');
  });
});

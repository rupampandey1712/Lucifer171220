import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { ArrivalGuideEditorPage, ArrivalGuideSection } from './ArrivalGuide';
import type { ArrivalGuide } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const base: ArrivalGuide = {
  reservationId: 'r1', propertyTitle: 'Sunny flat', addressLine: '', city: 'Lisbon', country: 'PT', latitude: null, longitude: null,
  checkInTime: '15:00:00', checkOutTime: '11:00:00', houseRules: null, hostHasGuide: true, guideAvailableFrom: '2099-05-25',
  secretsAvailableFrom: '2099-05-31', guideVisible: false, secretsVisible: false, directions: null, accessInstructions: null,
  parking: null, wifiName: null, wifiPassword: null, doorCode: null,
};

describe('digital check-in', () => {
  afterEach(() => vi.restoreAllMocks());

  it('tells the guest when the guide opens before revealing anything', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json(base));
    renderWithProviders(<ArrivalGuideSection reservationId="r1" />);
    expect(await screen.findByText(/opens on/)).toHaveTextContent('25 May 2099');
    expect(screen.queryByText('Door code')).not.toBeInTheDocument();
  });

  it('shows directions but keeps the codes locked until the day before', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ ...base, guideVisible: true, addressLine: '12 Rua Nova', directions: 'Tram 28' }));
    renderWithProviders(<ArrivalGuideSection reservationId="r1" />);
    expect(await screen.findByText('Tram 28')).toBeInTheDocument();
    expect(screen.getByText(/12 Rua Nova, Lisbon/)).toBeInTheDocument();
    expect(screen.getByText(/door code and Wi-Fi password appear here on 31 May 2099/)).toBeInTheDocument();
  });

  it('masks the door code until the guest asks to see it', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ ...base, guideVisible: true, secretsVisible: true, doorCode: '4815#', wifiName: 'Home', wifiPassword: 'pw' }));
    renderWithProviders(<ArrivalGuideSection reservationId="r1" />);
    const code = await screen.findByLabelText('Door code');
    expect(code).not.toHaveTextContent('4815#');
    await userEvent.click(screen.getByRole('button', { name: 'Show door code' }));
    expect(code).toHaveTextContent('4815#');
  });

  it('lets the host write the guide and save the codes', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (_u, init) =>
      init?.method === 'PUT' ? json({ propertyId: 'p1', ...JSON.parse(String(init.body)), updatedAt: '2026-12-11T10:00:00Z' }) : new Response(null, { status: 204 }));
    renderWithProviders(<Routes><Route path="/host/properties/:id/arrival" element={<ArrivalGuideEditorPage />} /></Routes>, '/host/properties/p1/arrival');

    expect(await screen.findByText(/No guide yet/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Getting there'), 'Tram 28');
    await userEvent.type(screen.getByLabelText('Door or lockbox code'), '4815#');
    await userEvent.click(screen.getByRole('button', { name: 'Save guide' }));

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(([, i]) => i?.method === 'PUT');
      expect(String(call![0])).toContain('/host/properties/p1/arrival-guide');
      expect(JSON.parse(String(call![1]!.body))).toMatchObject({ directions: 'Tram 28', doorCode: '4815#', wifiPassword: '' });
    });
  });
});

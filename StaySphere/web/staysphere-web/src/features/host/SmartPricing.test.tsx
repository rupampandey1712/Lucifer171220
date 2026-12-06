import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { SmartPricingPage } from './SmartPricing';
import type { PricingSuggestion } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const suggestion: PricingSuggestion = {
  propertyId: 'p1', title: 'Hidden cottage in Alfama', currency: 'EUR', currentBasePrice: 100, suggestedBasePrice: 118,
  currentWeekendAdjustmentPercent: 0, suggestedWeekendAdjustmentPercent: 10, confidence: 'Medium', comparableCount: 5,
  factors: [
    { label: 'Similar places nearby', impactPercent: 25, explanation: '5 similar listings in Lisbon charge a median of EUR 125 a night.' },
    { label: 'Reviews', impactPercent: -5, explanation: 'New listings without reviews usually book faster starting a little below the market.' },
  ],
  calendar: [
    { date: '2027-03-10', suggested: 106, booked: false, note: 'Last minute' },
    { date: '2027-03-11', suggested: null, booked: true, note: 'Booked' },
  ],
};

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

describe('SmartPricingPage', () => {
  afterEach(() => vi.restoreAllMocks());

  it('explains the suggestion and applies the (editable) price', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) =>
      String(input).endsWith('/apply') ? json({ ...suggestion, currentBasePrice: 115, currentWeekendAdjustmentPercent: 10 }) : (void init, json(suggestion)));
    renderWithProviders(<Routes><Route path="/host/properties/:id/pricing" element={<SmartPricingPage />} /></Routes>, '/host/properties/p1/pricing');

    expect(await screen.findByText('5 similar listings in Lisbon charge a median of EUR 125 a night.')).toBeInTheDocument();
    expect(screen.getByText('+25%')).toBeInTheDocument();
    expect(screen.getByText('-5%')).toBeInTheDocument();
    expect(screen.getByText('Booked')).toBeInTheDocument();

    const price = screen.getByLabelText(/Nightly price/);
    expect(price).toHaveValue(118);
    await userEvent.clear(price);
    await userEvent.type(price, '115');
    await userEvent.click(screen.getByRole('button', { name: 'Apply price' }));

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(([u]) => String(u).endsWith('/apply'));
      expect(JSON.parse(String(call![1]!.body))).toEqual({ basePrice: 115, weekendAdjustmentPercent: 10 });
    });
  });
});

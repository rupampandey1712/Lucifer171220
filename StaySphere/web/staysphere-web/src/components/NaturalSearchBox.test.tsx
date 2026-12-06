import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import { NaturalSearchBox, searchUrl, UnderstoodBanner } from './NaturalSearchBox';
import type { InterpretedSearch } from '@/api/types';

const interpreted: InterpretedSearch = {
  location: 'Lisbon', checkIn: '2027-06-01', checkOut: '2027-06-08', guests: 4, minPrice: null, maxPrice: 150,
  propertyTypes: ['Apartment'], amenities: ['parking', 'wifi'], bedrooms: null, petsAllowed: null, instantBook: null, sort: 'Recommended',
  understood: ['Lisbon', '1 Jun – 8 Jun (7 nights)', '4 guests', 'Up to 150/night'], engine: 'Gemini',
};

function SearchRoute() {
  const location = useLocation();
  return <><p data-testid="url">{location.pathname + location.search}</p><UnderstoodBanner /></>;
}

function renderBox() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={['/']}>
        <Routes><Route path="/" element={<NaturalSearchBox />} /><Route path="/search" element={<SearchRoute />} /></Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('NaturalSearchBox', () => {
  afterEach(() => vi.restoreAllMocks());

  it('builds the URL the search page already understands', () => {
    expect(searchUrl(interpreted)).toBe('/search?location=Lisbon&checkIn=2027-06-01&checkOut=2027-06-08&guests=4&maxPrice=150&propertyTypes=Apartment&amenities=parking&amenities=wifi');
  });

  it('sends the description, opens the results and shows what was understood', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify(interpreted), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    renderBox();

    await userEvent.type(screen.getByLabelText('Describe your trip'), 'flat in Lisbon for 4');
    await userEvent.click(screen.getByRole('button', { name: 'Search with description' }));

    expect(await screen.findByTestId('url')).toHaveTextContent('/search?location=Lisbon&checkIn=2027-06-01');
    expect(screen.getByRole('status')).toHaveTextContent('Searching for:');
    expect(screen.getByText('4 guests')).toBeInTheDocument();
    await waitFor(() => expect(JSON.parse(String(fetchSpy.mock.calls[0][1]!.body))).toEqual({ query: 'flat in Lisbon for 4' }));
  });

  it('stays put when nothing could be understood', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify({ ...interpreted, understood: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    renderBox();

    await userEvent.type(screen.getByLabelText('Describe your trip'), 'hmm');
    await userEvent.click(screen.getByRole('button', { name: 'Search with description' }));

    await waitFor(() => expect(globalThis.fetch).toHaveBeenCalled());
    expect(screen.queryByTestId('url')).not.toBeInTheDocument();
  });
});

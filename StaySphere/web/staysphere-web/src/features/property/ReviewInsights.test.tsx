import { screen, waitFor } from '@testing-library/react';
import { ReviewInsights } from './ReviewInsights';
import { renderWithProviders } from '@/test/utils';

const digest = {
  summary: 'Guests rate this place 4.7 out of 5 across 6 reviews. They especially mention how clean it is.',
  highlights: ['How clean it is', 'The helpful, responsive host'], considerations: ['One guest mentioned unclear check-in instructions'],
  tags: [{ code: 'spotless', label: 'Spotless' }], reviewCount: 6, engine: 'Gemini', generatedAt: '2026-12-06T08:00:00Z',
};

describe('ReviewInsights', () => {
  afterEach(() => vi.restoreAllMocks());

  it('shows the digest and says when an AI wrote it', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify(digest), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    renderWithProviders(<ReviewInsights propertyId="p1" />);

    expect(await screen.findByText('What guests say')).toBeInTheDocument();
    expect(screen.getByText('The helpful, responsive host')).toBeInTheDocument();
    expect(screen.getByText('One guest mentioned unclear check-in instructions')).toBeInTheDocument();
    expect(screen.getByText('Spotless')).toBeInTheDocument();
    expect(screen.getByText(/AI summary of 6 reviews/)).toBeInTheDocument();
  });

  it('renders nothing until a digest exists', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(null, { status: 204 }));
    const { container } = renderWithProviders(<ReviewInsights propertyId="p1" />);
    await waitFor(() => expect(fetchSpy).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });
});

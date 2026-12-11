import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ListingWriterPanel } from './ListingWriter';
import type { ListingDraft } from '@/api/types';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const draft: ListingDraft = {
  title: 'Bright apartment in Lisbon', description: 'Say hello to your apartment base in Lisbon!\n\nYou\'ll have a pool.',
  highlights: ['Sleeps 4', 'Pool'], warnings: ['Mentions a hot tub, which isn\'t in your amenities. Add it, or edit the text before saving.'],
  engine: 'Rules', remainingToday: 19,
};

describe('listing writer', () => {
  afterEach(() => vi.restoreAllMocks());

  it('sends the notes and tone, shows the draft with its warnings, and applies it on request', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockResolvedValue(json(draft));
    const onApply = vi.fn();
    renderWithProviders(<ListingWriterPanel propertyId="p1" onApply={onApply} />);

    await userEvent.type(screen.getByLabelText(/What makes your place special/), 'Sunny balcony');
    await userEvent.click(screen.getByRole('radio', { name: 'Lively' }));
    await userEvent.click(screen.getByRole('button', { name: /Write a draft/ }));

    expect(await screen.findByTestId('draft-title')).toHaveTextContent('Bright apartment in Lisbon');
    expect(screen.getByRole('list', { name: 'Check before using' })).toHaveTextContent('hot tub');
    expect(screen.getByText('19 left today')).toBeInTheDocument();
    const [url, init] = fetchSpy.mock.calls[0];
    expect(String(url)).toContain('/host/properties/p1/listing-writer');
    expect(JSON.parse(String(init!.body))).toEqual({ notes: 'Sunny balcony', tone: 'Lively' });

    await userEvent.click(screen.getByRole('button', { name: 'Use description' }));
    expect(onApply).toHaveBeenLastCalledWith({ description: draft.description });
    await userEvent.click(screen.getByRole('button', { name: 'Use both' }));
    expect(onApply).toHaveBeenLastCalledWith({ title: draft.title, description: draft.description });
    expect(screen.getByRole('button', { name: /Write another version/ })).toBeInTheDocument();
  });

  it('explains when the daily limit is used up', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({ title: 'Too many requests', status: 429, detail: "You've used the listing writer 20 times today. Try again tomorrow." }, 429));
    renderWithProviders(<><ListingWriterPanel propertyId="p1" onApply={vi.fn()} /></>);
    await userEvent.click(screen.getByRole('button', { name: /Write a draft/ }));
    await waitFor(() => expect(screen.queryByTestId('draft-title')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: /Write a draft/ })).toBeEnabled();
  });
});

import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { MessagesPage } from './MessagesPage';
import type { ConversationDto, MessageDto } from '@/api/types';
import { useAuthStore } from '@/lib/auth-store';
import { renderWithProviders } from '@/test/utils';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const conversation: ConversationDto = {
  id: 'c1', propertyId: 'p1', propertyTitle: 'Sea view flat', propertyImageUrl: null, reservationId: null, otherUserId: 'host', otherUserName: 'Rita',
  otherUserAvatarUrl: null, lastMessage: 'Pay me directly', lastMessageAt: new Date().toISOString(), unreadCount: 0,
};
const message = (m: Partial<MessageDto>): MessageDto => ({
  id: crypto.randomUUID(), conversationId: 'c1', senderId: 'host', body: '', sentAt: new Date().toISOString(), isRead: false, ...m,
});

describe('messages: trust notices', () => {
  beforeEach(() => {
    useAuthStore.setState({ user: { id: 'me' } as never });
    Element.prototype.scrollIntoView = vi.fn(); // not implemented by jsdom
  });
  afterEach(() => vi.restoreAllMocks());

  it('warns the recipient about off-platform payment and explains hidden contact details to the sender', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (url) => {
      const u = String(url);
      if (u.includes('/messages?')) return json({
        items: [
          message({ senderId: 'me', body: 'Email me at [contact hidden]', safety: { kind: 'contact', notice: 'Contact details were hidden. You can share them once a booking is confirmed.' } }),
          message({ body: 'Pay me directly by bank transfer', safety: { kind: 'payment', notice: 'Be careful: this message mentions paying outside StaySphere.' } }),
          message({ body: 'See you soon!' }),
        ],
        page: 1, pageSize: 100, totalCount: 3,
      });
      if (u.endsWith('/conversations')) return json([conversation]);
      return new Response(null, { status: 204 });
    });
    renderWithProviders(<Routes><Route path="/messages/:conversationId" element={<MessagesPage />} /></Routes>, '/messages/c1');

    const warning = await screen.findByRole('alert');
    expect(warning).toHaveTextContent('Be careful: this message mentions paying outside StaySphere.');
    expect(screen.getByRole('note')).toHaveTextContent('once a booking is confirmed');
    expect(screen.getByText('Email me at [contact hidden]')).toBeInTheDocument();
    expect(screen.getAllByRole('alert')).toHaveLength(1); // ordinary messages carry no notice
  });
});

describe('messages: translation', () => {
  const options = { available: true, languages: [{ code: 'en', name: 'English', nativeName: 'English' }, { code: 'es', name: 'Spanish', nativeName: 'Español' }] };
  const spanish = message({ id: 'm-es', body: '¿Podemos llegar a las tres?', language: 'es' });
  const english = message({ id: 'm-en', body: 'See you at three.', language: 'en' });
  const scam = message({ id: 'm-scam', body: 'Págame por transferencia', language: 'es' });

  const setup = (opts: typeof options | { available: false; languages: [] }, translate: (ids: string[]) => Response) => {
    const posts: string[][] = [];
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
      const u = String(url);
      if (u.endsWith('/translation')) return json(opts);
      if (u.endsWith('/translations')) {
        const ids = JSON.parse(String(init?.body)).messageIds as string[];
        posts.push(ids);
        return translate(ids);
      }
      if (u.includes('/messages?')) return json({ items: [spanish, english, scam], page: 1, pageSize: 100, totalCount: 3 });
      if (u.endsWith('/conversations')) return json([{ ...conversation, otherUserLanguage: 'es' }]);
      return new Response(null, { status: 204 });
    });
    renderWithProviders(<Routes><Route path="/messages/:conversationId" element={<MessagesPage />} /></Routes>, '/messages/c1');
    return posts;
  };
  const translated = (ids: string[]) => json(ids.map((id) => id === 'm-scam'
    ? { messageId: id, language: 'en', sourceLanguage: 'es', text: 'Pay me by bank transfer', translated: true, safety: { kind: 'payment', notice: 'Be careful: paying outside StaySphere.' } }
    : { messageId: id, language: 'en', sourceLanguage: 'es', text: 'Can we arrive at three?', translated: true }));

  beforeEach(() => {
    useAuthStore.setState({ user: { id: 'me', preferredLanguage: 'en' } as never });
    Element.prototype.scrollIntoView = vi.fn();
    localStorage.removeItem('staysphere.autoTranslate');
  });
  afterEach(() => vi.restoreAllMocks());

  it('translates a message on request and switches back to the original', async () => {
    const user = userEvent.setup();
    const posts = setup(options, translated);

    expect(await screen.findByText(/reads Spanish/)).toBeInTheDocument();
    const buttons = await screen.findAllByRole('button', { name: 'Translate' });
    expect(buttons).toHaveLength(2); // not the message already in English
    await user.click(buttons[0]);

    expect(await screen.findByText('Can we arrive at three?')).toBeInTheDocument();
    expect(posts).toEqual([['m-es']]);
    expect(screen.getByText(/Translated from Spanish/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Show original' }));
    expect(screen.getByText('¿Podemos llegar a las tres?')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Show translation' }));
    expect(screen.getByText('Can we arrive at three?')).toBeInTheDocument();
  });

  it('auto-translates incoming messages in one request and shows what the translation revealed', async () => {
    const user = userEvent.setup();
    const posts = setup(options, translated);
    await user.click(await screen.findByRole('button', { name: /Auto-translate/ }));

    expect(await screen.findByText('Pay me by bank transfer')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Auto-translate · English/ })).toHaveAttribute('aria-pressed', 'true');
    expect(posts).toEqual([['m-es', 'm-scam']]);
    expect(screen.getByRole('alert')).toHaveTextContent('Be careful: paying outside StaySphere.');
    expect(localStorage.getItem('staysphere.autoTranslate')).toBe('1');
  });

  it('offers a retry when translation fails', async () => {
    const user = userEvent.setup();
    setup(options, () => json({ title: 'Translation isn\'t available right now.' }, 503));
    await user.click((await screen.findAllByRole('button', { name: 'Translate' }))[0]);
    expect(await screen.findByText(/Couldn't translate/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });

  it('hides translation when no model is configured', async () => {
    setup({ available: false, languages: [] }, translated);
    expect(await screen.findByText('¿Podemos llegar a las tres?')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Translate' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Auto-translate/ })).not.toBeInTheDocument();
  });
});

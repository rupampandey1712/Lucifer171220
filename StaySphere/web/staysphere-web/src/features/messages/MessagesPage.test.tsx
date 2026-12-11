import { screen } from '@testing-library/react';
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

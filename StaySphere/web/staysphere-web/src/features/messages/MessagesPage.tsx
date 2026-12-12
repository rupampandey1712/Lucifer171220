import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { ArrowLeft, Check, CheckCheck, EyeOff, FileText, Flag, Languages, MessageSquare, Paperclip, Send, ShieldAlert } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { api, ApiError } from '@/api/client';
import type { ConversationDto, MessageDto, Paged } from '@/api/types';
import { EmptyState, ErrorState, Skeleton } from '@/components/ui';
import { useAuthStore } from '@/lib/auth-store';
import { relativeTime } from '@/lib/format';
import { invokeRealtime, onRealtime } from '@/lib/realtime';
import { toast } from '@/lib/toast';
import { usePageTitle } from '@/lib/a11y';
import { languageName, mayNeedTranslation, useAutoTranslate, useMessageTranslations, useTranslationOptions, type TranslationState } from './translation';

export function MessagesPage() {
  const { conversationId } = useParams();
  usePageTitle('Messages');
  const conversations = useQuery({ queryKey: ['conversations'], queryFn: () => api<ConversationDto[]>('/conversations') });
  const active = conversations.data?.find((c) => c.id === conversationId);

  return (
    <div className="container-page py-6">
      <div className="grid h-[calc(100vh-9rem)] overflow-hidden rounded-2xl border border-slate-200 md:grid-cols-[340px_1fr]">
        <aside className={clsx('overflow-y-auto border-r border-slate-200', conversationId && 'hidden md:block')}>
          <h1 className="sticky top-0 border-b border-slate-200 bg-white px-5 py-4 text-xl font-bold">Messages</h1>
          {conversations.isLoading ? <div className="space-y-3 p-4">{Array.from({ length: 4 }, (_, i) => <Skeleton key={i} className="h-16" />)}</div>
            : conversations.isError ? <div className="p-4"><ErrorState error={conversations.error} /></div>
            : conversations.data!.length === 0 ? <p className="p-6 text-sm text-slate-500">No conversations yet. Message a host from any listing.</p>
            : (
              <ul>
                {conversations.data!.map((c) => (
                  <li key={c.id}>
                    <Link to={`/messages/${c.id}`} className={clsx('flex gap-3 border-b border-slate-100 px-5 py-4 hover:bg-slate-50', c.id === conversationId && 'bg-slate-100')}>
                      <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-full bg-slate-800 font-semibold text-white">{c.otherUserName[0]}</span>
                      <div className="min-w-0 flex-1">
                        <div className="flex justify-between gap-2"><p className="truncate font-semibold">{c.otherUserName}</p><span className="shrink-0 text-xs text-slate-500">{relativeTime(c.lastMessageAt)}</span></div>
                        <p className="truncate text-xs text-slate-500">{c.propertyTitle}</p>
                        <p className={clsx('truncate text-sm', c.unreadCount ? 'font-semibold text-slate-900' : 'text-slate-600')}>{c.lastMessage}</p>
                      </div>
                      {c.unreadCount > 0 && <span className="self-center rounded-full bg-coral-600 px-2 text-xs font-bold text-white">{c.unreadCount}</span>}
                    </Link>
                  </li>
                ))}
              </ul>
            )}
        </aside>
        <section className={clsx('flex min-h-0 flex-col', !conversationId && 'hidden md:flex')}>
          {conversationId ? <Chat conversationId={conversationId} conversation={active} />
            : <div className="flex flex-1 items-center justify-center p-8"><EmptyState icon={<MessageSquare className="h-7 w-7" />} title="Select a conversation" description="Your messages with hosts and guests appear here in real time." /></div>}
        </section>
      </div>
    </div>
  );
}

function Chat({ conversationId, conversation }: { conversationId: string; conversation?: ConversationDto }) {
  const me = useAuthStore((s) => s.user?.id);
  const target = useAuthStore((s) => s.user?.preferredLanguage) ?? 'en';
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [text, setText] = useState('');
  const [typing, setTyping] = useState(false);
  const bottom = useRef<HTMLDivElement>(null);
  const lastTyping = useRef(0);

  const messages = useQuery({ queryKey: ['messages', conversationId], queryFn: () => api<Paged<MessageDto>>(`/conversations/${conversationId}/messages?pageSize=100`) });

  useEffect(() => {
    api(`/conversations/${conversationId}/read`, { method: 'POST' }).then(() => qc.invalidateQueries({ queryKey: ['conversations'] })).catch(() => undefined);
    const offTyping = onRealtime('Typing', (e) => {
      if ((e as { conversationId: string }).conversationId !== conversationId) return;
      setTyping(true);
      setTimeout(() => setTyping(false), 3000);
    });
    const offRead = onRealtime('ReadReceipt', () => qc.invalidateQueries({ queryKey: ['messages', conversationId] }));
    const offMsg = onRealtime('ReceiveMessage', (m) => {
      if ((m as MessageDto).conversationId === conversationId && (m as MessageDto).senderId !== me) invokeRealtime('MarkRead', conversationId).catch(() => undefined);
    });
    return () => { offTyping(); offRead(); offMsg(); };
  }, [conversationId, qc, me]);

  const options = useTranslationOptions();
  const canTranslate = options.data?.available === true;
  const [auto, setAuto] = useAutoTranslate();
  const translations = useMessageTranslations(conversationId, target, messages.data?.items, me, auto, canTranslate);
  const [showOriginal, setShowOriginal] = useState<Set<string>>(new Set());
  const toggleOriginal = (id: string) => setShowOriginal((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });
  const targetName = languageName(target, options.data) ?? 'your language';
  const otherLanguage = conversation?.otherUserLanguage && conversation.otherUserLanguage !== target ? languageName(conversation.otherUserLanguage, options.data) : undefined;

  useEffect(() => { bottom.current?.scrollIntoView({ behavior: 'smooth' }); }, [messages.data?.items.length, typing]);

  const send = useMutation({
    mutationFn: (body: string) => api<MessageDto>(`/conversations/${conversationId}/messages`, { method: 'POST', body: { body } }),
    onMutate: async (body) => {
      // Optimistic append — the server copy replaces it on refetch.
      const key = ['messages', conversationId];
      const previous = qc.getQueryData<Paged<MessageDto>>(key);
      if (previous) qc.setQueryData(key, { ...previous, items: [...previous.items, { id: `tmp-${Date.now()}`, conversationId, senderId: me!, body, sentAt: new Date().toISOString(), isRead: false }] });
      return { previous };
    },
    onError: (e, _v, ctx) => { qc.setQueryData(['messages', conversationId], ctx?.previous); toast.error((e as Error).message); },
    onSettled: () => { qc.invalidateQueries({ queryKey: ['messages', conversationId] }); qc.invalidateQueries({ queryKey: ['conversations'] }); },
  });

  const fileInput = useRef<HTMLInputElement>(null);
  const attach = useMutation({
    mutationFn: (file: File) => {
      const form = new FormData();
      form.append('file', file);
      if (text.trim()) form.append('caption', text.trim());
      return api<MessageDto>(`/conversations/${conversationId}/attachments`, { method: 'POST', body: form, timeoutMs: 60000 });
    },
    onSuccess: () => { setText(''); qc.invalidateQueries({ queryKey: ['messages', conversationId] }); qc.invalidateQueries({ queryKey: ['conversations'] }); },
    onError: (e) => toast.error(e instanceof ApiError ? e.message : 'Could not send the file'),
  });
  const onFile = (file?: File) => {
    if (!file) return;
    if (file.size > MAX_ATTACHMENT_BYTES) { toast.error('Files can be up to 5 MB.'); return; }
    attach.mutate(file);
  };

  const report = useMutation({
    mutationFn: () => api(`/conversations/${conversationId}/report`, { method: 'POST', body: { targetType: 'Conversation', targetId: conversationId, reason: 'Reported from chat' } }),
    onSuccess: () => toast.success('Thanks — our trust & safety team will review this conversation.'),
  });

  const onType = (v: string) => {
    setText(v);
    if (Date.now() - lastTyping.current > 2000) {
      lastTyping.current = Date.now();
      invokeRealtime('Typing', conversationId).catch(() => undefined);
    }
  };

  return (
    <>
      <header className="flex items-center justify-between border-b border-slate-200 px-4 py-3">
        <div className="flex items-center gap-3">
          <button className="md:hidden" onClick={() => navigate('/messages')} aria-label="Back"><ArrowLeft className="h-5 w-5" /></button>
          <div>
            <p className="font-semibold">{conversation?.otherUserName ?? 'Conversation'}</p>
            <p className="text-xs text-slate-500">{conversation?.propertyTitle}{canTranslate && otherLanguage && <> · reads {otherLanguage}</>}</p>
          </div>
        </div>
        <div className="flex items-center gap-1">
          {canTranslate && (
            <button type="button" className={clsx('btn-ghost !py-1.5 text-xs', auto && '!bg-brand-50 !text-brand-800')} aria-pressed={auto}
              onClick={() => setAuto(!auto)} title={`Translate messages into ${targetName} as they arrive`}>
              <Languages className="h-3.5 w-3.5" /> Auto-translate{auto ? ` · ${targetName}` : ''}
            </button>
          )}
          <button className="btn-ghost !py-1.5 text-xs" onClick={() => report.mutate()}><Flag className="h-3.5 w-3.5" /> Report</button>
        </div>
      </header>
      <div className="flex-1 space-y-3 overflow-y-auto bg-slate-50 p-4" aria-live="polite">
        {messages.isLoading && <Skeleton className="h-16 w-2/3" />}
        {messages.data?.items.map((m) => {
          const mine = m.senderId === me;
          const translation = canTranslate && mayNeedTranslation(m, me, target) ? translations.state[m.id] : undefined;
          const translated = typeof translation === 'object' && translation.translated ? translation : undefined;
          const original = showOriginal.has(m.id);
          return (
            <div key={m.id} className={clsx('flex flex-col', mine ? 'items-end' : 'items-start')}>
              <div className={clsx('max-w-[75%] rounded-2xl px-4 py-2.5 text-sm shadow-sm', mine ? 'rounded-br-md bg-brand-700 text-white' : 'rounded-bl-md bg-white')}>
                {m.attachment && <Attachment attachment={m.attachment} mine={mine} />}
                {m.body && <p className="whitespace-pre-wrap break-words" lang={translated && !original ? translated.language : m.language ?? undefined}>
                  {translated && !original ? translated.text : m.body}
                </p>}
                {canTranslate && mayNeedTranslation(m, me, target) && (
                  <TranslationControls state={translation} translated={translated} original={original} sourceName={languageName(translated?.sourceLanguage ?? m.language, options.data)}
                    onTranslate={() => translations.request([m.id])} onToggle={() => toggleOriginal(m.id)} />
                )}
                <p className={clsx('mt-1 flex items-center justify-end gap-1 text-[10px]', mine ? 'text-teal-100' : 'text-slate-500')}>
                  {relativeTime(m.sentAt)} {mine && (m.isRead ? <CheckCheck className="h-3 w-3" aria-label="Read" /> : <Check className="h-3 w-3" aria-label="Sent" />)}
                </p>
              </div>
              {m.safety && <SafetyNotice safety={m.safety} mine={mine} />}
              {translated?.safety && <SafetyNotice safety={translated.safety} mine={mine} />}
            </div>
          );
        })}
        {typing && <p className="text-xs text-slate-500 italic">{conversation?.otherUserName ?? 'They'} is typing…</p>}
        <div ref={bottom} />
      </div>
      <form className="flex gap-2 border-t border-slate-200 p-3" onSubmit={(e) => { e.preventDefault(); if (text.trim()) { send.mutate(text.trim()); setText(''); } }}>
        <input ref={fileInput} type="file" accept="image/jpeg,image/png,image/webp,application/pdf" className="hidden" aria-hidden tabIndex={-1}
          onChange={(e) => { onFile(e.target.files?.[0]); e.target.value = ''; }} />
        <button type="button" className="btn-secondary !px-3" onClick={() => fileInput.current?.click()} disabled={attach.isPending} aria-label="Attach a photo or PDF">
          <Paperclip className="h-4 w-4" />
        </button>
        <input className="input" placeholder="Write a message…" value={text} onChange={(e) => onType(e.target.value)} maxLength={4000} aria-label="Message" />
        <button className="btn-primary" disabled={!text.trim()} aria-label="Send"><Send className="h-4 w-4" /></button>
      </form>
    </>
  );
}

const MAX_ATTACHMENT_BYTES = 5 * 1024 * 1024;

/** Under a message from the other side: translate it, or say what it was translated from with a way back to the original. */
function TranslationControls({ state, translated, original, sourceName, onTranslate, onToggle }: {
  state?: TranslationState; translated?: Extract<TranslationState, object>; original: boolean; sourceName?: string;
  onTranslate: () => void; onToggle: () => void;
}) {
  const link = 'font-medium text-brand-700 underline-offset-2 hover:underline';
  if (state === 'loading') return <p className="mt-1 text-[11px] text-slate-500" role="status">Translating…</p>;
  if (state === 'error')
    return <p className="mt-1 text-[11px] text-slate-500">Couldn't translate. <button type="button" className={link} onClick={onTranslate}>Try again</button></p>;
  if (translated)
    return (
      <p className="mt-1 flex items-center gap-1 text-[11px] text-slate-500">
        <Languages className="h-3 w-3" aria-hidden />
        {original ? 'Original' : `Translated${sourceName ? ` from ${sourceName}` : ''}`} ·
        <button type="button" className={link} onClick={onToggle}>{original ? 'Show translation' : 'Show original'}</button>
      </p>
    );
  if (state) return null; // already in the reader's language
  return <button type="button" className={clsx('mt-1 text-[11px]', link)} onClick={onTranslate}>Translate</button>;
}

type SafetyDto = NonNullable<MessageDto['safety']>;

/** Trust notice under a message: a warning to the recipient of an off-platform payment request, otherwise a quiet note. */
function SafetyNotice({ safety, mine }: { safety: SafetyDto; mine: boolean }) {
  const warning = safety.kind === 'payment' && !mine;
  const Icon = safety.kind === 'payment' ? ShieldAlert : EyeOff;
  return (
    <p role={warning ? 'alert' : 'note'} className={clsx('mt-1 flex max-w-[75%] items-start gap-1.5 text-xs',
      warning ? 'rounded-lg border border-amber-300 bg-amber-50 px-3 py-2 text-amber-900' : 'text-slate-500')}>
      <Icon className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden />
      <span>{safety.notice}</span>
    </p>
  );
}

type AttachmentDto = NonNullable<MessageDto['attachment']>;

/** Attachments are private: fetched with the user's token and shown from a short-lived object URL. */
function Attachment({ attachment, mine }: { attachment: AttachmentDto; mine: boolean }) {
  const isImage = attachment.contentType.startsWith('image/');
  const path = attachment.url.replace(/^\/api\/v1/, '');
  const blob = useQuery({ queryKey: ['attachment', attachment.url], queryFn: () => api<Blob>(path, { responseType: 'blob' }), enabled: isImage, staleTime: Infinity });
  const [src, setSrc] = useState<string>();
  useEffect(() => {
    if (!blob.data) return;
    const url = URL.createObjectURL(blob.data);
    setSrc(url);
    return () => URL.revokeObjectURL(url);
  }, [blob.data]);

  const download = async () => {
    try {
      const file = await api<Blob>(path, { responseType: 'blob', timeoutMs: 60000 });
      const url = URL.createObjectURL(file);
      const a = document.createElement('a');
      a.href = url;
      a.download = attachment.fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (e) {
      toast.error((e as Error).message);
    }
  };

  if (isImage)
    return src
      ? <button type="button" onClick={download} className="mb-2 block" aria-label={`Download ${attachment.fileName}`}><img src={src} alt={attachment.fileName} className="max-h-64 rounded-lg" /></button>
      : <Skeleton className="mb-2 h-40 w-56" />;
  return (
    <button type="button" onClick={download} className={clsx('mb-2 flex items-center gap-2 rounded-lg px-3 py-2 text-left', mine ? 'bg-brand-800' : 'bg-slate-100')}>
      <FileText className="h-5 w-5 shrink-0" aria-hidden />
      <span className="min-w-0"><span className="block truncate font-medium">{attachment.fileName}</span><span className="text-xs opacity-75">PDF · {Math.ceil(attachment.sizeBytes / 1024)} KB</span></span>
    </button>
  );
}

import { useMutation, useQuery } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState } from 'react';
import { api } from '@/api/client';
import type { MessageDto, MessageTranslation, TranslationOptions } from '@/api/types';

export function useTranslationOptions() {
  return useQuery({ queryKey: ['translation-options'], queryFn: () => api<TranslationOptions>('/translation'), staleTime: 60 * 60 * 1000 });
}

export function languageName(code: string | null | undefined, options?: TranslationOptions) {
  if (!code) return undefined;
  return options?.languages.find((l) => l.code === code)?.name ?? code.toUpperCase();
}

const AUTO_KEY = 'staysphere.autoTranslate';

/** Whether incoming messages in another language are translated automatically (remembered on this device). */
export function useAutoTranslate(): [boolean, (on: boolean) => void] {
  const [on, setOn] = useState(() => {
    try { return localStorage.getItem(AUTO_KEY) === '1'; } catch { return false; }
  });
  const set = useCallback((value: boolean) => {
    setOn(value);
    try { localStorage.setItem(AUTO_KEY, value ? '1' : '0'); } catch { /* private mode: keep it for this session */ }
  }, []);
  return [on, set];
}

export type TranslationState = MessageTranslation | 'loading' | 'error';

/** Whether a message from the other side could need translating into `target`. Unknown languages may: the reader decides. */
export function mayNeedTranslation(m: MessageDto, me: string | undefined, target: string) {
  return m.senderId !== me && !!m.body?.trim() && !m.id.startsWith('tmp-') && m.language !== target;
}

/**
 * Translations of one conversation's messages into `target`, fetched on demand (or automatically for messages known to be
 * in another language). Results are cached server-side, so re-opening a conversation is cheap.
 */
export function useMessageTranslations(conversationId: string, target: string, messages: MessageDto[] | undefined, me: string | undefined,
  auto: boolean, enabled: boolean) {
  const [state, setState] = useState<Record<string, TranslationState>>({});
  const requested = useRef(new Set<string>());

  // A different conversation or language starts afresh.
  useEffect(() => { setState({}); requested.current = new Set(); }, [conversationId, target]);

  const translate = useMutation({
    mutationFn: (ids: string[]) => api<MessageTranslation[]>(`/conversations/${conversationId}/translations`, { method: 'POST', body: { messageIds: ids, language: target } }),
    onMutate: (ids) => setState((s) => ({ ...s, ...Object.fromEntries(ids.map((id) => [id, 'loading' as const])) })),
    onSuccess: (results, ids) => setState((s) => {
      const next: Record<string, TranslationState> = { ...s };
      for (const id of ids) next[id] = 'error'; // anything the server couldn't translate
      for (const r of results) next[r.messageId] = r;
      return next;
    }),
    onError: (_e, ids) => setState((s) => ({ ...s, ...Object.fromEntries(ids.map((id) => [id, 'error' as const])) })),
  });
  const { mutate } = translate;

  const request = useCallback((ids: string[]) => {
    const fresh = ids.filter((id) => !requested.current.has(id) || state[id] === 'error');
    if (fresh.length === 0) return;
    fresh.forEach((id) => requested.current.add(id));
    for (let i = 0; i < fresh.length; i += 20) mutate(fresh.slice(i, i + 20));
  }, [mutate, state]);

  useEffect(() => {
    if (!auto || !enabled || !messages) return;
    const ids = messages.filter((m) => m.language && mayNeedTranslation(m, me, target) && !requested.current.has(m.id)).map((m) => m.id);
    if (ids.length) request(ids);
  }, [auto, enabled, messages, me, target, request]);

  return { state, request };
}

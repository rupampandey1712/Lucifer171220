import { useMutation, useQuery } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { Bot, Send, Sparkles, X } from 'lucide-react';
import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { api } from '@/api/client';
import type { AgentInfo, AssistantReply, ConfirmActionResult } from '@/api/types';
import { Spinner, SafeImg } from '@/components/ui';
import { useAuthStore } from '@/lib/auth-store';
import { money } from '@/lib/format';
import { useFeatureFlags } from '@/lib/hooks';
import { toast } from '@/lib/toast';

interface Turn { role: 'user' | 'assistant'; text: string; reply?: AssistantReply }

const GREETINGS: Record<string, string> = {
  travel: "Hi! I'm your StaySphere travel assistant. Tell me where you're going, your dates, group size and budget — I'll search real listings for you.",
  recommendation: "Tell me what you like (place, budget, style) and I'll recommend stays — or ask for places similar to one you've seen.",
  host: 'I can summarise your listings, booking requests, performance and earnings.',
  support: 'I can look up your trips, explain refunds, cancel a reservation (after you confirm) or open a ticket with our team.',
  admin: 'Ask me about platform metrics, trends and fraud alerts.',
};

const AGENT_SUGGESTIONS: Record<string, string[]> = {
  recommendation: ['Recommend a cabin in the mountains', 'Show me more like the first one'],
  host: ['Do I have any booking requests?', 'How are my earnings?', 'Summarise my listings'],
  support: ['Show my trips', 'What refund would I get if I cancel?', 'Open a ticket with support'],
  admin: ['Give me a platform overview', 'Any fraud alerts?'],
};

const SUGGESTIONS = ['Find a family-friendly place in Goa for 4 people under ₹8,000 per night', 'Find me a 2-bedroom apartment in London under £400 with wifi', 'Which places in Lisbon have parking?', 'Plan a 5-day trip to Kyoto'];

export function AssistantWidget() {
  const flags = useFeatureFlags();
  const user = useAuthStore((s) => s.user);
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [input, setInput] = useState('');
  const [agent, setAgent] = useState('travel');
  const [turns, setTurns] = useState<Turn[]>([{ role: 'assistant', text: GREETINGS.travel }]);
  const [conversationId, setConversationId] = useState<string | null>(null);
  // The server decides which agents this user may use (and enforces it again on every message).
  const agents = useQuery({ queryKey: ['ai-agents', user?.id ?? 'anon'], queryFn: () => api<AgentInfo[]>('/ai/agents'), enabled: open, staleTime: 5 * 60_000 });
  const currentAgent = agents.data?.find((a) => a.key === agent);
  useEffect(() => {
    // Signed out (or lost a role) while a privileged agent was selected: fall back to the travel assistant.
    if (agents.data && !agents.data.some((a) => a.key === agent)) switchAgent('travel');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [agents.data]);
  const switchAgent = (key: string) => {
    setAgent(key);
    setConversationId(null);
    setTurns([{ role: 'assistant', text: GREETINGS[key] ?? GREETINGS.travel }]);
  };
  const bottom = useRef<HTMLDivElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const field = useRef<HTMLInputElement>(null);
  // A non-modal dialog: the page stays usable behind it, but opening moves focus to the message field and Escape
  // closes it and puts focus back on the button.
  useEffect(() => { if (open) field.current?.focus(); }, [open]);
  const onDialogKey = (e: KeyboardEvent) => {
    if (e.key !== 'Escape') return;
    e.stopPropagation();
    setOpen(false);
    toggle.current?.focus();
  };
  useEffect(() => { bottom.current?.scrollIntoView({ behavior: 'smooth' }); }, [turns]);

  const send = useMutation({
    mutationFn: (message: string) => api<AssistantReply>('/ai/messages', { method: 'POST', body: { conversationId, message, agent }, timeoutMs: 90000 }),
    onSuccess: (reply) => { setConversationId(reply.conversationId); setTurns((t) => [...t, { role: 'assistant', text: reply.reply, reply }]); },
    onError: (e) => setTurns((t) => [...t, { role: 'assistant', text: `Sorry — ${(e as Error).message}` }]),
  });

  // Human-in-the-loop: nothing is booked until the user presses Confirm (server re-checks price & availability).
  const confirm = useMutation({
    mutationFn: ({ id, approve }: { id: string; approve: boolean }) => api<ConfirmActionResult>(`/ai/actions/${id}/confirm`, { method: 'POST', body: { approve } }),
    onSuccess: (r) => {
      setTurns((t) => [...t.map((x) => (x.reply?.pendingAction ? { ...x, reply: { ...x.reply, pendingAction: undefined } } : x)), { role: 'assistant', text: r.message }]);
      if (r.reservationId && agent !== 'support') { setOpen(false); navigate(`/book/${r.reservationId}`); }
    },
    onError: (e) => toast.error((e as Error).message),
  });

  if (flags.data && !flags.data.AiAssistant) return null;
  const submit = (text: string) => {
    if (!text.trim() || send.isPending) return;
    setTurns((t) => [...t, { role: 'user', text }]);
    setInput('');
    send.mutate(text);
  };

  return (
    <>
      <button ref={toggle} onClick={() => setOpen((o) => !o)} aria-expanded={open} aria-controls={open ? 'ai-assistant' : undefined}
        aria-label={open ? 'Close AI assistant' : 'Ask AI travel assistant'}
        className="fixed right-5 bottom-5 z-[900] flex items-center gap-2 rounded-full bg-gradient-to-r from-brand-700 to-teal-500 px-5 py-3.5 font-semibold text-white shadow-2xl transition hover:scale-105">
        {open ? <X className="h-5 w-5" aria-hidden /> : <Sparkles className="h-5 w-5" aria-hidden />} <span className="hidden sm:inline">{open ? 'Close' : 'Ask AI'}</span>
      </button>
      {open && (
        <section id="ai-assistant" role="dialog" aria-label="AI travel assistant" onKeyDown={onDialogKey} className="fixed right-5 bottom-24 z-[900] flex h-[min(640px,75vh)] w-[min(420px,calc(100vw-2.5rem))] flex-col overflow-hidden rounded-3xl border border-slate-200 bg-white shadow-2xl animate-fade-in">
          <header className="flex items-center gap-3 bg-gradient-to-r from-brand-800 to-brand-600 px-5 py-4 text-white">
            <Bot className="h-6 w-6" aria-hidden /><div><p className="font-semibold">{currentAgent?.displayName ?? 'Travel assistant'}</p><p className="text-xs text-teal-100">{currentAgent?.description ?? 'Answers from live listings · never books without your OK'}</p></div>
          </header>
          {agents.data && agents.data.length > 1 && (
            <div role="group" aria-label="Choose an assistant" className="flex gap-1 overflow-x-auto border-b border-slate-200 px-3 py-2">
              {agents.data.map((a) => (
                <button key={a.key} aria-pressed={a.key === agent} onClick={() => switchAgent(a.key)}
                  className={clsx('shrink-0 rounded-full px-3 py-1 text-xs font-medium', a.key === agent ? 'bg-brand-700 text-white' : 'bg-slate-100 text-slate-700 hover:bg-slate-200')}>
                  {a.displayName}
                </button>
              ))}
            </div>
          )}
          <div className="flex-1 space-y-4 overflow-y-auto p-4" role="log" aria-label="Conversation">
            {turns.map((t, i) => (
              <div key={i} className={clsx('flex', t.role === 'user' ? 'justify-end' : 'justify-start')}>
                <div className={clsx('max-w-[90%] rounded-2xl px-4 py-2.5 text-sm', t.role === 'user' ? 'rounded-br-md bg-slate-900 text-white' : 'rounded-bl-md bg-slate-100')}>
                  <p className="whitespace-pre-wrap">{t.text.replace(/\*\*/g, '')}</p>
                  {t.reply && t.reply.properties.length > 0 && (
                    <div className="mt-3 space-y-2">
                      {t.reply.properties.slice(0, 3).map((p) => (
                        <Link key={p.id} to={`/property/${p.id}`} className="flex gap-3 rounded-xl bg-white p-2 shadow-sm hover:ring-1 hover:ring-slate-300">
                          {p.imageUrl && <SafeImg src={p.imageUrl} alt="" className="h-14 w-16 rounded-lg object-cover" />}
                          <div className="min-w-0 text-xs"><p className="truncate font-semibold">{p.title}</p><p className="text-slate-500">{p.city} · {p.rating ? `${p.rating.toFixed(1)}★` : 'New'}</p><p className="font-semibold">{money(p.nightlyPrice, p.currency, true)} / night</p></div>
                        </Link>
                      ))}
                    </div>
                  )}
                  {t.reply?.pendingAction && (
                    <div className="mt-3 rounded-xl border border-amber-300 bg-amber-50 p-3">
                      <p className="text-xs font-semibold text-amber-900">Confirmation required</p>
                      <p className="mt-1 text-xs text-amber-900">{t.reply.pendingAction.summary}</p>
                      {user ? (
                        <div className="mt-2 flex gap-2">
                          <button className="btn-primary !py-1.5 text-xs" disabled={confirm.isPending} onClick={() => confirm.mutate({ id: t.reply!.pendingAction!.id, approve: true })}>
                            {t.reply.pendingAction.kind === 'reservation_cancellation' ? 'Confirm cancellation' : 'Confirm hold'}
                          </button>
                          <button className="btn-secondary !py-1.5 text-xs" onClick={() => confirm.mutate({ id: t.reply!.pendingAction!.id, approve: false })}>No thanks</button>
                        </div>
                      ) : <Link to="/login" className="btn-primary mt-2 !py-1.5 text-xs">Log in to book</Link>}
                    </div>
                  )}
                  {t.reply && t.reply.toolsUsed.length > 0 && <p className="mt-2 text-[10px] text-slate-600">tools: {t.reply.toolsUsed.join(', ')} · {t.reply.provider}</p>}
                </div>
              </div>
            ))}
            {send.isPending && <div className="flex items-center gap-2 text-sm text-slate-500"><Spinner className="h-4 w-4" /> <span role="status">Searching listings…</span></div>}
            {turns.length === 1 && (
              <div className="flex flex-wrap gap-2">{(AGENT_SUGGESTIONS[agent] ?? SUGGESTIONS).map((s) => <button key={s} className="rounded-full border border-slate-200 px-3 py-1.5 text-left text-xs hover:bg-slate-50" onClick={() => submit(s)}>{s}</button>)}</div>
            )}
            <div ref={bottom} />
          </div>
          <form className="flex gap-2 border-t border-slate-200 p-3" onSubmit={(e) => { e.preventDefault(); submit(input); }}>
            <input ref={field} className="input" placeholder="e.g. Cabin in Banff for 2, 2027-01-10 to 2027-01-14" value={input} onChange={(e) => setInput(e.target.value)} maxLength={1000} aria-label="Message the assistant" />
            <button className="btn-primary" disabled={!input.trim() || send.isPending} aria-label="Send"><Send className="h-4 w-4" aria-hidden /></button>
          </form>
        </section>
      )}
    </>
  );
}

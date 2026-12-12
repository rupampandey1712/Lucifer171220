import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { AlertTriangle, CalendarClock, Check, Copy, ExternalLink, RefreshCw, Sparkles, Trash2, UserPlus, Users } from 'lucide-react';
import { useState } from 'react';
import { Link } from 'react-router';
import { api, toQuery } from '@/api/client';
import type { Cleaner, CleaningSettings, Turnover, TurnoverSchedule } from '@/api/types';
import { Badge, EmptyState, ErrorState, Modal, PageHeader, Skeleton, StatCard } from '@/components/ui';
import { dayLabel, duration, windowLabel } from '@/features/cleaning/format';
import { money } from '@/lib/format';
import { toast } from '@/lib/toast';

type Tab = 'schedule' | 'team' | 'settings';
const TABS: [Tab, string][] = [['schedule', 'Schedule'], ['team', 'Team'], ['settings', 'Listing settings']];

/** Cleaning between stays: the turnover schedule, the cleaning team and what each listing needs. */
export function HostCleaningPage() {
  const [tab, setTab] = useState<Tab>('schedule');
  const cleaners = useQuery({ queryKey: ['host', 'cleaning', 'cleaners'], queryFn: () => api<Cleaner[]>('/host/cleaning/cleaners') });
  const settings = useQuery({ queryKey: ['host', 'cleaning', 'settings'], queryFn: () => api<CleaningSettings[]>('/host/cleaning/settings') });

  return (
    <>
      <PageHeader title="Cleaning" subtitle="Turnovers between stays are planned from your bookings and imported calendars." />
      <div className="mb-6 flex gap-1 border-b border-slate-200" role="tablist" aria-label="Cleaning">
        {TABS.map(([key, label]) => (
          <button key={key} type="button" role="tab" aria-selected={tab === key} onClick={() => setTab(key)}
            className={clsx('-mb-px border-b-2 px-4 py-2 text-sm font-medium', tab === key ? 'border-brand-700 text-brand-800' : 'border-transparent text-slate-500 hover:text-slate-800')}>
            {label}{key === 'team' && cleaners.data ? ` (${cleaners.data.length})` : ''}
          </button>
        ))}
      </div>
      <div role="tabpanel">
        {tab === 'schedule' && <SchedulePanel cleaners={cleaners.data ?? []} listings={settings.data ?? []} onAddCleaner={() => setTab('team')} />}
        {tab === 'team' && <TeamPanel query={cleaners} />}
        {tab === 'settings' && <SettingsPanel query={settings} cleaners={cleaners.data ?? []} />}
      </div>
    </>
  );
}

// ------------------------------------------------------------------ schedule

function SchedulePanel({ cleaners, listings, onAddCleaner }: { cleaners: Cleaner[]; listings: CleaningSettings[]; onAddCleaner: () => void }) {
  const [propertyId, setPropertyId] = useState('');
  const params = { propertyId: propertyId || undefined };
  const schedule = useQuery({
    queryKey: ['host', 'cleaning', 'turnovers', params],
    queryFn: () => api<TurnoverSchedule>(`/host/cleaning/turnovers${toQuery(params)}`),
  });
  const [noteFor, setNoteFor] = useState<Turnover>();

  if (schedule.isLoading) return <div className="space-y-3">{Array.from({ length: 4 }, (_, i) => <Skeleton key={i} className="h-24" />)}</div>;
  if (schedule.isError) return <ErrorState error={schedule.error} onRetry={() => schedule.refetch()} />;
  const s = schedule.data!;
  const open = s.turnovers.filter((t) => t.status === 'Scheduled' || t.status === 'Started');
  const days = groupByDay(s.turnovers);

  return (
    <>
      <div className="mb-6 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <StatCard label="To clean" value={open.length} hint="in the next 30 days" icon={<CalendarClock className="h-5 w-5" />} />
        <StatCard label="Nobody assigned" value={s.unassigned} icon={<Users className="h-5 w-5" />} />
        <StatCard label="Tight turnarounds" value={s.tight} hint="less time than a clean takes" icon={<AlertTriangle className="h-5 w-5" />} />
        <StatCard label="Problems reported" value={s.issues} icon={<AlertTriangle className="h-5 w-5" />} />
      </div>

      {cleaners.length === 0 && (
        <div className="mb-6 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-brand-200 bg-brand-50 px-4 py-3 text-sm text-brand-900">
          <span>Add the people who clean for you to assign them turnovers. They get a private link to their schedule — no account needed.</span>
          <button type="button" className="btn-primary" onClick={onAddCleaner}><UserPlus className="h-4 w-4" /> Add a cleaner</button>
        </div>
      )}

      {listings.length > 1 && (
        <select className="input mb-4 !w-auto max-w-xs" aria-label="Listing" value={propertyId} onChange={(e) => setPropertyId(e.target.value)}>
          <option value="">All listings</option>
          {listings.map((l) => <option key={l.propertyId} value={l.propertyId}>{l.propertyTitle}</option>)}
        </select>
      )}

      {s.turnovers.length === 0 ? (
        <EmptyState icon={<Sparkles className="h-7 w-7" />} title="No cleanings coming up"
          description="When guests book — here or on a calendar you import — a cleaning is planned for each checkout day." />
      ) : (
        <div className="space-y-6">
          {days.map(([day, items]) => (
            <section key={day} aria-label={dayLabel(day)}>
              <h2 className="mb-2 text-sm font-semibold uppercase tracking-wide text-slate-500">{dayLabel(day)}</h2>
              <ul className="space-y-3">{items.map((t) => <TurnoverCard key={t.id} turnover={t} cleaners={cleaners} onNote={() => setNoteFor(t)} />)}</ul>
            </section>
          ))}
        </div>
      )}

      {s.payThisMonth.length > 0 && (
        <section className="card mt-8 p-5" aria-label="Pay this month">
          <h2 className="mb-3 font-semibold">Pay this month</h2>
          <ul className="divide-y divide-slate-100 text-sm">
            {s.payThisMonth.map((p) => (
              <li key={`${p.cleanerId}-${p.currency}`} className="flex justify-between py-2">
                <span>{p.cleanerName} · {p.turnovers} {p.turnovers === 1 ? 'cleaning' : 'cleanings'}</span>
                <span className="font-semibold">{money(p.amount, p.currency)}</span>
              </li>
            ))}
          </ul>
        </section>
      )}

      {noteFor && <NoteModal turnover={noteFor} onClose={() => setNoteFor(undefined)} />}
    </>
  );
}

function groupByDay(turnovers: Turnover[]): [string, Turnover[]][] {
  const map = new Map<string, Turnover[]>();
  for (const t of turnovers) map.set(t.date, [...(map.get(t.date) ?? []), t]);
  return [...map.entries()];
}

function useUpdateTurnover() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, cleanerId, hostNote }: { id: string; cleanerId: string | null; hostNote: string | null }) =>
      api<Turnover>(`/host/cleaning/turnovers/${id}`, { method: 'PUT', body: { cleanerId, hostNote } }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['host', 'cleaning'] }),
    onError: (e) => toast.error((e as Error).message),
  });
}

function TurnoverCard({ turnover: t, cleaners, onNote }: { turnover: Turnover; cleaners: Cleaner[]; onNote: () => void }) {
  const qc = useQueryClient();
  const update = useUpdateTurnover();
  const complete = useMutation({
    mutationFn: () => api<Turnover>(`/host/cleaning/turnovers/${t.id}/complete`, { method: 'POST', body: {} }),
    onSuccess: () => { toast.success('Marked as cleaned'); qc.invalidateQueries({ queryKey: ['host', 'cleaning'] }); },
    onError: (e) => toast.error((e as Error).message),
  });
  const isOpen = t.status === 'Scheduled' || t.status === 'Started';
  // A cleaner who has left the team still shows on their past jobs.
  const formerCleaner = t.cleanerId && !cleaners.some((c) => c.id === t.cleanerId);

  return (
    <li className={clsx('card p-4', t.status === 'Done' && 'opacity-75')}>
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <p className="font-semibold">{t.propertyTitle}</p>
          <p className="text-sm text-slate-600">{windowLabel(t)}</p>
          <p className="mt-1 text-xs text-slate-500">
            {t.guestName ? `${t.guestName} checks out` : t.source !== 'StaySphere' ? `Guest from ${t.source}` : 'Checkout'}
            {t.pay != null && ` · pay ${money(t.pay, t.currency)}`}
          </p>
        </div>
        <div className="flex flex-wrap gap-1.5">
          {t.status === 'Done' && <Badge tone="green"><Check className="mr-1 h-3 w-3" />Done{t.completedBy === 'cleaner' ? ' by cleaner' : ''}</Badge>}
          {t.status === 'Started' && <Badge tone="blue">In progress</Badge>}
          {isOpen && !t.cleanerId && <Badge tone="red">Nobody assigned</Badge>}
          {isOpen && t.tight && <Badge tone="amber">Tight: {duration(t.windowMinutes ?? 0)} window</Badge>}
          {t.source !== 'StaySphere' && <Badge tone="slate">{t.source}</Badge>}
        </div>
      </div>

      {t.issueNote && (
        <p role="alert" className="mt-3 flex items-start gap-2 rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-800">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden /><span><strong>Problem reported:</strong> {t.issueNote}</span>
        </p>
      )}
      {t.completionNote && <p className="mt-2 text-sm text-slate-600">Cleaner's note: “{t.completionNote}”</p>}
      {t.hostNote && <p className="mt-2 text-sm text-slate-600">Your note: {t.hostNote}</p>}

      {isOpen && (
        <div className="mt-3 flex flex-wrap items-center gap-2">
          <select className="input !w-auto !py-1.5 text-sm" aria-label={`Cleaner for ${t.propertyTitle} on ${dayLabel(t.date)}`}
            value={t.cleanerId ?? ''} disabled={update.isPending}
            onChange={(e) => update.mutate({ id: t.id, cleanerId: e.target.value || null, hostNote: t.hostNote ?? null })}>
            <option value="">Nobody assigned</option>
            {formerCleaner && <option value={t.cleanerId!}>{t.cleanerName} (left the team)</option>}
            {cleaners.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
          <button type="button" className="btn-ghost !py-1.5 text-sm" onClick={onNote}>{t.hostNote ? 'Edit note' : 'Add a note'}</button>
          <button type="button" className="btn-secondary !py-1.5 text-sm" disabled={complete.isPending} onClick={() => complete.mutate()}>
            <Check className="h-4 w-4" /> Mark done
          </button>
        </div>
      )}
    </li>
  );
}

function NoteModal({ turnover, onClose }: { turnover: Turnover; onClose: () => void }) {
  const [note, setNote] = useState(turnover.hostNote ?? '');
  const update = useUpdateTurnover();
  return (
    <Modal open onClose={onClose} title={`Note for the cleaner · ${turnover.propertyTitle}`}>
      <form onSubmit={(e) => { e.preventDefault(); update.mutate({ id: turnover.id, cleanerId: turnover.cleanerId ?? null, hostNote: note.trim() || null }, { onSuccess: onClose }); }}>
        <label className="label" htmlFor="turnover-note">Shown on their schedule for this cleaning</label>
        <textarea id="turnover-note" className="input" rows={4} maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)}
          placeholder="e.g. Extra towels are in the hall cupboard; the guests asked for a cot." />
        <div className="mt-4 flex justify-end gap-2">
          <button type="button" className="btn-ghost" onClick={onClose}>Cancel</button>
          <button className="btn-primary" disabled={update.isPending}>Save note</button>
        </div>
      </form>
    </Modal>
  );
}

// ------------------------------------------------------------------ team

function TeamPanel({ query }: { query: ReturnType<typeof useQuery<Cleaner[]>> }) {
  const qc = useQueryClient();
  const [form, setForm] = useState({ name: '', email: '', phone: '' });
  const refresh = () => qc.invalidateQueries({ queryKey: ['host', 'cleaning'] });
  const add = useMutation({
    mutationFn: () => api<Cleaner>('/host/cleaning/cleaners', { method: 'POST', body: { name: form.name, email: form.email || null, phone: form.phone || null } }),
    onSuccess: (c) => { toast.success(`${c.name} added. Share their link so they can see their jobs.`); setForm({ name: '', email: '', phone: '' }); refresh(); },
    onError: (e) => toast.error((e as Error).message),
  });
  const rotate = useMutation({
    mutationFn: (id: string) => api<Cleaner>(`/host/cleaning/cleaners/${id}/link/rotate`, { method: 'POST' }),
    onSuccess: () => { toast.success('New link created. The old one no longer works.'); refresh(); },
    onError: (e) => toast.error((e as Error).message),
  });
  const remove = useMutation({
    mutationFn: (id: string) => api(`/host/cleaning/cleaners/${id}`, { method: 'DELETE' }),
    onSuccess: () => { toast.success('Removed from your team'); refresh(); },
    onError: (e) => toast.error((e as Error).message),
  });
  const copy = async (c: Cleaner) => {
    const url = `${window.location.origin}${c.link}`;
    try { await navigator.clipboard.writeText(url); toast.success(`Link for ${c.name} copied`); } catch { toast.info(url); }
  };

  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_320px]">
      <div>
        {query.isLoading ? <Skeleton className="h-32" />
          : query.isError ? <ErrorState error={query.error} onRetry={() => query.refetch()} />
          : query.data!.length === 0 ? (
            <EmptyState icon={<Users className="h-7 w-7" />} title="No cleaners yet"
              description="Add the people who clean your listings. Each gets a private link with their jobs, addresses and checklists." />
          ) : (
            <ul className="space-y-3">
              {query.data!.map((c) => (
                <li key={c.id} className="card flex flex-wrap items-center justify-between gap-3 p-4">
                  <div>
                    <p className="font-semibold">{c.name}</p>
                    <p className="text-sm text-slate-500">{[c.email, c.phone].filter(Boolean).join(' · ') || 'No contact details'}</p>
                    <p className="text-xs text-slate-500">{c.upcomingJobs} upcoming {c.upcomingJobs === 1 ? 'cleaning' : 'cleanings'}</p>
                  </div>
                  <div className="flex flex-wrap gap-1">
                    <button type="button" className="btn-secondary !py-1.5 text-sm" onClick={() => copy(c)}><Copy className="h-4 w-4" /> Copy link</button>
                    <Link to={c.link} target="_blank" rel="noreferrer" className="btn-ghost !py-1.5 text-sm" aria-label={`Open ${c.name}'s schedule`}><ExternalLink className="h-4 w-4" /></Link>
                    <button type="button" className="btn-ghost !py-1.5 text-sm" aria-label={`New link for ${c.name}`} title="New link (the old one stops working)"
                      onClick={() => confirm(`Create a new link for ${c.name}? The current one will stop working.`) && rotate.mutate(c.id)}><RefreshCw className="h-4 w-4" /></button>
                    <button type="button" className="btn-ghost !py-1.5 text-sm text-red-700" aria-label={`Remove ${c.name}`}
                      onClick={() => confirm(`Remove ${c.name}? Their link stops working and their upcoming cleanings become unassigned.`) && remove.mutate(c.id)}><Trash2 className="h-4 w-4" /></button>
                  </div>
                </li>
              ))}
            </ul>
          )}
      </div>
      <form className="card h-fit space-y-3 p-5" onSubmit={(e) => { e.preventDefault(); add.mutate(); }}>
        <h2 className="font-semibold">Add a cleaner</h2>
        <div><label className="label" htmlFor="cl-name">Name</label><input id="cl-name" className="input" required maxLength={80} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} /></div>
        <div><label className="label" htmlFor="cl-email">Email (for new jobs and reminders)</label><input id="cl-email" type="email" className="input" maxLength={254} value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} /></div>
        <div><label className="label" htmlFor="cl-phone">Phone</label><input id="cl-phone" className="input" maxLength={40} value={form.phone} onChange={(e) => setForm({ ...form, phone: e.target.value })} /></div>
        <button className="btn-primary w-full" disabled={add.isPending || !form.name.trim()}><UserPlus className="h-4 w-4" /> Add to team</button>
      </form>
    </div>
  );
}

// ------------------------------------------------------------------ listing settings

function SettingsPanel({ query, cleaners }: { query: ReturnType<typeof useQuery<CleaningSettings[]>>; cleaners: Cleaner[] }) {
  if (query.isLoading) return <Skeleton className="h-48" />;
  if (query.isError) return <ErrorState error={query.error} onRetry={() => query.refetch()} />;
  if (query.data!.length === 0)
    return <EmptyState icon={<Sparkles className="h-7 w-7" />} title="No listings yet" description="Create a listing to set how it's cleaned." />;
  return <div className="grid gap-4 lg:grid-cols-2">{query.data!.map((s) => <ListingSettingsForm key={s.propertyId} settings={s} cleaners={cleaners} />)}</div>;
}

const DURATIONS = [60, 90, 120, 150, 180, 240, 300, 360, 480];

function ListingSettingsForm({ settings: s, cleaners }: { settings: CleaningSettings; cleaners: Cleaner[] }) {
  const qc = useQueryClient();
  const [cleanerId, setCleanerId] = useState(s.defaultCleanerId ?? '');
  const [minutes, setMinutes] = useState(s.durationMinutes);
  const [pay, setPay] = useState(s.pay?.toString() ?? '');
  const [checklist, setChecklist] = useState(s.checklist.join('\n'));
  const id = s.propertyId.slice(0, 8);
  const save = useMutation({
    mutationFn: () => api<CleaningSettings>(`/host/cleaning/settings/${s.propertyId}`, {
      method: 'PUT',
      body: { defaultCleanerId: cleanerId || null, durationMinutes: minutes, pay: pay === '' ? null : Number(pay), checklist: checklist.split('\n').map((l) => l.trim()).filter(Boolean) },
    }),
    onSuccess: () => { toast.success(`Saved for ${s.propertyTitle}`); qc.invalidateQueries({ queryKey: ['host', 'cleaning'] }); },
    onError: (e) => toast.error((e as Error).message),
  });

  return (
    <form className="card space-y-3 p-5" aria-label={`Cleaning for ${s.propertyTitle}`} onSubmit={(e) => { e.preventDefault(); save.mutate(); }}>
      <div>
        <h2 className="font-semibold">{s.propertyTitle}</h2>
        <p className="text-xs text-slate-500">Checkout {s.checkOutTime} · check-in {s.checkInTime}</p>
      </div>
      <div className="grid gap-3 sm:grid-cols-3">
        <div><label className="label" htmlFor={`cs-cleaner-${id}`}>Default cleaner</label>
          <select id={`cs-cleaner-${id}`} className="input" value={cleanerId} onChange={(e) => setCleanerId(e.target.value)}>
            <option value="">Nobody</option>
            {cleaners.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select></div>
        <div><label className="label" htmlFor={`cs-time-${id}`}>A clean takes</label>
          <select id={`cs-time-${id}`} className="input" value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
            {[...new Set([...DURATIONS, minutes])].sort((a, b) => a - b).map((m) => <option key={m} value={m}>{duration(m)}</option>)}
          </select></div>
        <div><label className="label" htmlFor={`cs-pay-${id}`}>Pay per clean ({s.currency})</label>
          <input id={`cs-pay-${id}`} className="input" type="number" min={0} step="0.01" inputMode="decimal" value={pay} onChange={(e) => setPay(e.target.value)} /></div>
      </div>
      <div><label className="label" htmlFor={`cs-list-${id}`}>Checklist (one task per line)</label>
        <textarea id={`cs-list-${id}`} className="input" rows={5} value={checklist} onChange={(e) => setChecklist(e.target.value)}
          placeholder={'Fresh linen and towels\nClean the bathroom\nEmpty the bins'} /></div>
      <button className="btn-primary" disabled={save.isPending}>Save</button>
    </form>
  );
}

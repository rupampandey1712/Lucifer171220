import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, CalendarSync as CalendarSyncIcon, Check, Copy, RefreshCw, Trash2 } from 'lucide-react';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { api } from '@/api/client';
import type { CalendarImport, CalendarSync } from '@/api/types';
import { Badge, EmptyState, ErrorState, Modal, PageHeader, PageLoader, Spinner } from '@/components/ui';
import { relativeTime, stayLabel } from '@/lib/format';
import { toast } from '@/lib/toast';

const MAX_IMPORTS = 5;

/** Host page: share this listing's calendar with other sites, and import theirs so nobody double-books. */
export function CalendarSyncPage() {
  const { id = '' } = useParams();
  const qc = useQueryClient();
  const key = ['calendar-sync', id];
  const sync = useQuery({ queryKey: key, queryFn: () => api<CalendarSync>(`/host/properties/${id}/calendar-sync`), gcTime: 0 });
  const [confirmRotate, setConfirmRotate] = useState(false);

  const onData = (d: CalendarSync) => qc.setQueryData(key, d);
  const rotate = useMutation({
    mutationFn: () => api<CalendarSync>(`/host/properties/${id}/calendar-sync/export/rotate`, { method: 'POST' }),
    onSuccess: (d) => { onData(d); setConfirmRotate(false); toast.success('New link created. Update it on your other sites.'); },
    onError: (e) => toast.error((e as Error).message),
  });

  if (sync.isPending) return <PageLoader />;
  if (sync.isError) return <ErrorState error={sync.error} onRetry={() => sync.refetch()} />;
  const d = sync.data;

  return (
    <div className="max-w-3xl space-y-6">
      <PageHeader title="Calendar sync" subtitle="Listing on other sites too? Sync calendars both ways so a night booked anywhere is blocked everywhere." />

      <section className="card p-6" aria-labelledby="export-title">
        <h2 id="export-title" className="font-semibold">1. Share your StaySphere calendar</h2>
        <p className="mt-1 text-sm text-slate-600">
          Paste this link into the other site's "import calendar" setting. It lists your StaySphere bookings and the dates you've blocked, with no guest details.
          Keep it private: anyone with the link can see when you're booked.
        </p>
        <CopyField value={d.exportUrl} label="Your calendar link" />
        <div className="mt-2 flex flex-wrap items-center justify-between gap-2 text-xs text-slate-500">
          <span>{d.exportLastFetchedAt ? `Last read by another site ${relativeTime(d.exportLastFetchedAt)}` : 'No site has read it yet'}</span>
          <button type="button" className="link" onClick={() => setConfirmRotate(true)}>Create a new link</button>
        </div>
      </section>

      <section className="card p-6" aria-labelledby="import-title">
        <h2 id="import-title" className="font-semibold">2. Import calendars from other sites</h2>
        <p className="mt-1 text-sm text-slate-600">
          Copy the calendar export link (iCal, usually ending in .ics) from Airbnb, Booking.com, Vrbo or your own calendar. Nights booked there are blocked here,
          checked every 30 minutes.
        </p>
        {d.imports.length === 0
          ? <div className="mt-4"><EmptyState icon={<CalendarSyncIcon className="h-8 w-8" />} title="No calendars imported yet" description="Add one below to block nights booked on other sites." /></div>
          : <ul className="mt-4 divide-y divide-slate-200" aria-label="Imported calendars">{d.imports.map((c) => <ImportRow key={c.id} propertyId={id} c={c} onData={onData} />)}</ul>}
        {d.imports.length < MAX_IMPORTS
          ? <AddImportForm propertyId={id} onData={onData} />
          : <p className="mt-4 text-sm text-slate-500">You can sync up to {MAX_IMPORTS} calendars per listing.</p>}
      </section>

      <Link to="/host/properties" className="link text-sm">Back to listings</Link>

      <Modal open={confirmRotate} onClose={() => setConfirmRotate(false)} title="Create a new calendar link?">
        <p className="text-slate-700">The current link stops working straight away, so every site using it stops getting your StaySphere bookings until you give it the new one.</p>
        <div className="mt-5 flex justify-end gap-2">
          <button type="button" className="btn-secondary" onClick={() => setConfirmRotate(false)}>Cancel</button>
          <button type="button" className="btn-primary" disabled={rotate.isPending} onClick={() => rotate.mutate()}>{rotate.isPending ? <Spinner /> : 'Create new link'}</button>
        </div>
      </Modal>
    </div>
  );
}

function CopyField({ value, label }: { value: string; label: string }) {
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    try { await navigator.clipboard.writeText(value); setCopied(true); setTimeout(() => setCopied(false), 2000); } catch { toast.error('Copy failed: select the link instead'); }
  };
  return (
    <div className="mt-3 flex gap-2">
      <input className="input font-mono text-xs" readOnly value={value} aria-label={label} onFocus={(e) => e.target.select()} />
      <button type="button" className="btn-secondary shrink-0" onClick={copy}>{copied ? <><Check className="h-4 w-4" /> Copied</> : <><Copy className="h-4 w-4" /> Copy</>}</button>
    </div>
  );
}

function ImportRow({ propertyId, c, onData }: { propertyId: string; c: CalendarImport; onData: (d: CalendarSync) => void }) {
  const base = `/host/properties/${propertyId}/calendar-sync/imports/${c.id}`;
  const syncNow = useMutation({
    mutationFn: () => api<CalendarSync>(`${base}/sync`, { method: 'POST' }),
    onSuccess: (d) => { onData(d); const now = d.imports.find((x) => x.id === c.id); if (now?.status === 'Ok') toast.success(`${c.name} is up to date`); else toast.error(now?.lastError ?? 'Sync failed'); },
    onError: (e) => toast.error((e as Error).message),
  });
  const remove = useMutation({
    mutationFn: () => api<CalendarSync>(base, { method: 'DELETE' }),
    onSuccess: (d) => { onData(d); toast.success(`Stopped syncing ${c.name}; its dates are free again`); },
    onError: (e) => toast.error((e as Error).message),
  });
  const tone = c.status === 'Ok' ? 'green' : c.status === 'Failing' ? 'red' : 'slate';

  return (
    <li className="py-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <p className="font-medium">{c.name} <Badge tone={tone}>{c.status === 'Ok' ? 'Synced' : c.status}</Badge></p>
          <p className="text-sm text-slate-500">
            {c.host} · {c.lastSyncedAt ? `synced ${relativeTime(c.lastSyncedAt)}` : 'not synced yet'}
            {c.status === 'Ok' && ` · ${c.blockedNights} night${c.blockedNights === 1 ? '' : 's'} blocked`}
          </p>
          {c.lastError && <p className="mt-1 text-sm text-red-700">{c.lastError}</p>}
        </div>
        <div className="flex gap-2">
          <button type="button" className="btn-secondary !py-1.5 text-xs" onClick={() => syncNow.mutate()} disabled={syncNow.isPending} aria-label={`Sync ${c.name} now`}>
            {syncNow.isPending ? <Spinner /> : <RefreshCw className="h-4 w-4" />} Sync now
          </button>
          <button type="button" className="btn-ghost !py-1.5 text-xs" onClick={() => remove.mutate()} disabled={remove.isPending} aria-label={`Remove ${c.name}`}>
            <Trash2 className="h-4 w-4" />
          </button>
        </div>
      </div>
      {c.conflicts.length > 0 && (
        <div className="mt-3 rounded-lg bg-amber-50 p-3 text-sm text-amber-900" role="alert">
          <p className="flex items-center gap-2 font-medium"><AlertTriangle className="h-4 w-4" /> Possible double booking</p>
          <p className="mt-1">{c.name} shows a booking on nights that are also booked on StaySphere: {c.conflicts.map((r) => stayLabel(r.start, r.end)).join('; ')}. Contact the guests to sort it out.</p>
        </div>
      )}
    </li>
  );
}

function AddImportForm({ propertyId, onData }: { propertyId: string; onData: (d: CalendarSync) => void }) {
  const [name, setName] = useState('');
  const [url, setUrl] = useState('');
  const add = useMutation({
    mutationFn: () => api<CalendarSync>(`/host/properties/${propertyId}/calendar-sync/imports`, { method: 'POST', body: { name: name.trim(), url: url.trim() } }),
    onSuccess: (d) => {
      onData(d);
      const added = d.imports[d.imports.length - 1];
      if (added?.status === 'Ok') toast.success(`${added.name} imported: ${added.blockedNights} night${added.blockedNights === 1 ? '' : 's'} blocked`);
      else toast.error(`Added, but the first sync failed: ${added?.lastError ?? 'unknown error'}`);
      setName(''); setUrl('');
    },
    onError: (e) => toast.error((e as Error).message),
  });
  return (
    <form className="mt-5 grid gap-3 border-t border-slate-200 pt-5 sm:grid-cols-[1fr_2fr_auto] sm:items-end" onSubmit={(e) => { e.preventDefault(); add.mutate(); }}>
      <div><label className="label" htmlFor="cal-name">Name</label><input id="cal-name" className="input" maxLength={60} required value={name} onChange={(e) => setName(e.target.value)} placeholder="Airbnb" /></div>
      <div><label className="label" htmlFor="cal-url">Calendar link (.ics)</label><input id="cal-url" className="input" type="url" required value={url} onChange={(e) => setUrl(e.target.value)} placeholder="https://…" autoComplete="off" /></div>
      <button className="btn-primary" disabled={add.isPending}>{add.isPending ? <Spinner /> : 'Import'}</button>
    </form>
  );
}

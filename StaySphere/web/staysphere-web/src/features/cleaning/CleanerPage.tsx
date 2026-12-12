import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { AlertTriangle, CalendarPlus, Check, Clock, MapPin, Play, Sparkles } from 'lucide-react';
import { useState } from 'react';
import { useParams } from 'react-router';
import { api, ApiError } from '@/api/client';
import type { CleanerJob, CleanerSchedule } from '@/api/types';
import { Badge, EmptyState, ErrorState, Skeleton } from '@/components/ui';
import { money } from '@/lib/format';
import { toast } from '@/lib/toast';
import { usePageTitle } from '@/lib/a11y';
import { dayLabel, duration, windowLabel } from './format';

/**
 * A cleaner's schedule, opened from the private link their host shared — no account. Mobile first: what to clean when,
 * where (close to the day), the checklist, and buttons to start, finish or report a problem.
 */
export function CleanerPage() {
  const { token = '' } = useParams();
  usePageTitle('Cleaning schedule');
  const key = ['cleaning', token];
  const schedule = useQuery({ queryKey: key, queryFn: () => api<CleanerSchedule>(`/cleaning/${encodeURIComponent(token)}`), retry: false });

  return (
    <div className="container-page max-w-2xl py-6">
      {/* The link is the credential: keep it out of search engines and out of the Referer sent to maps. */}
      <meta name="robots" content="noindex" />
      <meta name="referrer" content="no-referrer" />
      {schedule.isLoading ? (
        <div className="space-y-3"><Skeleton className="h-10 w-2/3" />{Array.from({ length: 3 }, (_, i) => <Skeleton key={i} className="h-40" />)}</div>
      ) : schedule.isError ? (
        schedule.error instanceof ApiError && schedule.error.status === 404
          ? <EmptyState icon={<Sparkles className="h-7 w-7" />} title="This link doesn't work any more" description="Ask your host for a new link to your cleaning schedule." />
          : <ErrorState error={schedule.error} onRetry={() => schedule.refetch()} />
      ) : (
        <Schedule schedule={schedule.data!} token={token} />
      )}
    </div>
  );
}

function Schedule({ schedule: s, token }: { schedule: CleanerSchedule; token: string }) {
  const open = s.jobs.filter((j) => j.status === 'Scheduled' || j.status === 'Started');
  const done = s.jobs.filter((j) => j.status === 'Done').reverse();
  return (
    <>
      <header className="mb-6">
        <h1 className="text-2xl font-bold">Hi {s.cleanerName}</h1>
        <p className="text-slate-600">Your cleaning jobs for {s.hostName}.</p>
        <a href={s.calendarUrl} className="btn-secondary mt-3 inline-flex !py-1.5 text-sm"><CalendarPlus className="h-4 w-4" /> Add to my calendar</a>
      </header>
      {open.length === 0 ? (
        <EmptyState icon={<Sparkles className="h-7 w-7" />} title="No cleanings coming up" description="New jobs appear here (and by email) as soon as guests book." />
      ) : (
        <ul className="space-y-4" aria-label="Upcoming cleanings">{open.map((j) => <JobCard key={j.id} job={j} token={token} />)}</ul>
      )}
      {done.length > 0 && (
        <section className="mt-8" aria-label="Recently done">
          <h2 className="mb-2 text-sm font-semibold uppercase tracking-wide text-slate-500">Recently done</h2>
          <ul className="space-y-2">
            {done.map((j) => (
              <li key={j.id} className="flex items-center justify-between rounded-lg border border-slate-200 px-4 py-2 text-sm">
                <span>{dayLabel(j.date)} · {j.propertyTitle}</span><Badge tone="green"><Check className="mr-1 h-3 w-3" />Done</Badge>
              </li>
            ))}
          </ul>
        </section>
      )}
    </>
  );
}

type Action = 'start' | 'complete' | 'issue';

function JobCard({ job: j, token }: { job: CleanerJob; token: string }) {
  const qc = useQueryClient();
  const [form, setForm] = useState<'complete' | 'issue'>();
  const [note, setNote] = useState('');
  const [ticked, setTicked] = useTicked(j.id);
  const act = useMutation({
    mutationFn: ({ action, note }: { action: Action; note?: string }) =>
      api<CleanerJob>(`/cleaning/${encodeURIComponent(token)}/jobs/${j.id}/${action}`, { method: 'POST', body: action === 'start' ? undefined : { note: note || null } }),
    onSuccess: (_job, { action }) => {
      toast.success(action === 'complete' ? 'Thanks — marked as done.' : action === 'issue' ? 'Your host has been told.' : 'Started');
      setForm(undefined);
      setNote('');
      qc.invalidateQueries({ queryKey: ['cleaning', token] });
    },
    onError: (e) => toast.error((e as Error).message),
  });
  const allTicked = j.checklist.length > 0 && j.checklist.every((_, i) => ticked.includes(i));

  return (
    <li className="card p-4">
      <div className="flex items-start justify-between gap-3">
        <div>
          <p className="text-sm font-semibold uppercase tracking-wide text-brand-700">{dayLabel(j.date)}</p>
          <h2 className="text-lg font-semibold">{j.propertyTitle}</h2>
        </div>
        {j.status === 'Started' ? <Badge tone="blue">In progress</Badge> : j.sameDay ? <Badge tone="amber">Same-day</Badge> : null}
      </div>
      <p className="mt-1 flex items-start gap-1.5 text-sm text-slate-700"><Clock className="mt-0.5 h-4 w-4 shrink-0" aria-hidden />{windowLabel(j)} · about {duration(j.durationMinutes)}</p>
      {j.address
        ? <a className="mt-1 flex items-start gap-1.5 text-sm text-brand-700 underline-offset-2 hover:underline" target="_blank" rel="noreferrer"
            href={`https://www.google.com/maps/search/?api=1&query=${encodeURIComponent(j.address)}`}><MapPin className="mt-0.5 h-4 w-4 shrink-0" aria-hidden />{j.address}</a>
        : <p className="mt-1 flex items-center gap-1.5 text-sm text-slate-500"><MapPin className="h-4 w-4" aria-hidden />Address shown two weeks before</p>}
      {j.pay != null && <p className="mt-1 text-sm text-slate-600">Pay {money(j.pay, j.currency)}</p>}
      {j.hostNote && <p className="mt-3 rounded-lg bg-slate-50 px-3 py-2 text-sm"><strong>From your host:</strong> {j.hostNote}</p>}
      {j.issueNote && <p className="mt-3 flex items-start gap-2 text-sm text-red-800"><AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden />You reported: {j.issueNote}</p>}

      {j.checklist.length > 0 && (
        <fieldset className="mt-3">
          <legend className="mb-1 text-sm font-semibold">Checklist</legend>
          <ul className="space-y-1">
            {j.checklist.map((item, i) => (
              <li key={i}>
                <label className="flex items-start gap-2 text-sm">
                  <input type="checkbox" className="mt-0.5 h-4 w-4" checked={ticked.includes(i)}
                    onChange={(e) => setTicked(e.target.checked ? [...ticked, i] : ticked.filter((x) => x !== i))} />
                  <span className={clsx(ticked.includes(i) && 'text-slate-500 line-through')}>{item}</span>
                </label>
              </li>
            ))}
          </ul>
        </fieldset>
      )}

      {form ? (
        <form className="mt-4 space-y-2" onSubmit={(e) => { e.preventDefault(); act.mutate({ action: form, note }); }}>
          <label className="label" htmlFor={`note-${j.id}`}>{form === 'issue' ? 'What is the problem?' : 'Anything your host should know? (optional)'}</label>
          <textarea id={`note-${j.id}`} className="input" rows={3} maxLength={1000} required={form === 'issue'} minLength={form === 'issue' ? 3 : undefined}
            value={note} onChange={(e) => setNote(e.target.value)}
            placeholder={form === 'issue' ? 'e.g. The dishwasher is leaking.' : 'e.g. We are low on toilet paper.'} />
          <div className="flex gap-2">
            <button className={form === 'issue' ? 'btn-secondary' : 'btn-primary'} disabled={act.isPending}>{form === 'issue' ? 'Send to host' : 'Mark as done'}</button>
            <button type="button" className="btn-ghost" onClick={() => setForm(undefined)}>Cancel</button>
          </div>
        </form>
      ) : (
        <div className="mt-4 flex flex-wrap gap-2">
          {j.status === 'Scheduled' && (
            <button type="button" className="btn-secondary" disabled={act.isPending} onClick={() => act.mutate({ action: 'start' })}><Play className="h-4 w-4" /> Start</button>
          )}
          <button type="button" className={clsx('btn-primary', !allTicked && j.checklist.length > 0 && 'opacity-90')} onClick={() => setForm('complete')}>
            <Check className="h-4 w-4" /> Done
          </button>
          <button type="button" className="btn-ghost text-red-700" onClick={() => setForm('issue')}><AlertTriangle className="h-4 w-4" /> Report a problem</button>
        </div>
      )}
    </li>
  );
}

/** Ticked checklist items, remembered on this phone until the job is done. */
function useTicked(jobId: string): [number[], (v: number[]) => void] {
  const key = `staysphere.cleaning.${jobId}`;
  const [ticked, setState] = useState<number[]>(() => {
    try { return JSON.parse(localStorage.getItem(key) ?? '[]') as number[]; } catch { return []; }
  });
  const set = (v: number[]) => {
    setState(v);
    try { localStorage.setItem(key, JSON.stringify(v)); } catch { /* private mode: keep it in memory */ }
  };
  return [ticked, set];
}

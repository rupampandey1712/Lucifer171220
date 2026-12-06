import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CalendarDays, Check, CloudSun, RefreshCw, Sparkles, Ticket } from 'lucide-react';
import { useState } from 'react';
import { format, parseISO } from 'date-fns';
import { api, ApiError } from '@/api/client';
import type { ExperienceBooking, TripPlan, TripPlanItem } from '@/api/types';
import { ErrorState, Skeleton } from '@/components/ui';
import { money } from '@/lib/format';
import { toast } from '@/lib/toast';

function ExperienceItem({ item, guests }: { item: TripPlanItem; guests: number }) {
  const qc = useQueryClient();
  const [key] = useState(() => crypto.randomUUID());
  const [booked, setBooked] = useState(false);
  const book = useMutation({
    mutationFn: () => api<ExperienceBooking>(`/experiences/${item.experienceId}/bookings`, { method: 'POST', idempotencyKey: key, body: { slotId: item.slotId, guests } }),
    onSuccess: (b) => { setBooked(true); void qc.invalidateQueries({ queryKey: ['experience-bookings'] }); toast.success(`Booked ${b.experienceTitle}. Pay ${money(b.total, b.currency)} to your host on the day.`); },
    onError: (e) => toast.error(e instanceof ApiError ? e.message : 'Could not book this experience'),
  });
  return (
    <div className="mt-1 flex flex-wrap items-center gap-3 rounded-xl bg-brand-50 p-3">
      <Ticket className="h-4 w-4 text-brand-700" aria-hidden />
      <span className="text-sm">
        <span className="font-medium">{item.experienceTitle}</span>
        {item.startsAt && <> · {format(parseISO(item.startsAt), 'HH:mm')}</>}
        {item.pricePerGuest != null && <> · {money(item.pricePerGuest, item.currency ?? 'EUR')} per guest</>}
      </span>
      {booked
        ? <span className="ml-auto inline-flex items-center gap-1 text-sm font-medium text-emerald-700"><Check className="h-4 w-4" /> Booked</span>
        : <button className="btn-primary ml-auto !py-1.5 text-xs" disabled={book.isPending} onClick={() => book.mutate()}>{book.isPending ? 'Booking…' : `Book for ${guests}`}</button>}
    </div>
  );
}

/** Day-by-day plan for a confirmed, upcoming stay, with bookable experiences. */
export function TripPlanSection({ reservationId, guests }: { reservationId: string; guests: number }) {
  const qc = useQueryClient();
  const plan = useQuery({ queryKey: ['trip-plan', reservationId], queryFn: () => api<TripPlan>(`/reservations/${reservationId}/trip-plan`), retry: false });
  const again = useMutation({
    mutationFn: () => api<TripPlan>(`/reservations/${reservationId}/trip-plan/regenerate`, { method: 'POST', body: {} }),
    onSuccess: (p) => { qc.setQueryData(['trip-plan', reservationId], p); toast.success('Your trip has been planned again'); },
    onError: (e) => toast.error(e instanceof ApiError ? e.message : 'Could not plan the trip again'),
  });

  if (plan.isLoading) return <div className="card p-5"><p className="mb-3 flex items-center gap-2 font-semibold"><Sparkles className="h-4 w-4 text-brand-600" /> Planning your trip…</p><Skeleton className="h-40" /></div>;
  if (plan.isError) return plan.error instanceof ApiError && plan.error.status === 422 ? null : <ErrorState error={plan.error} onRetry={() => plan.refetch()} />;
  const p = plan.data!;
  const ai = p.engine !== 'Rules';

  return (
    <section className="card p-5" aria-labelledby="trip-plan">
      <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
        <h2 id="trip-plan" className="flex items-center gap-2 text-lg font-semibold"><Sparkles className="h-5 w-5 text-brand-600" aria-hidden /> Your trip plan</h2>
        <button className="btn-ghost !py-1 text-sm" disabled={again.isPending} onClick={() => again.mutate()}>
          <RefreshCw className={again.isPending ? 'h-4 w-4 animate-spin' : 'h-4 w-4'} /> Plan again
        </button>
      </div>
      <ol className="space-y-5">
        {p.days.map((d) => (
          <li key={d.date}>
            <div className="flex flex-wrap items-baseline gap-x-3">
              <h3 className="font-semibold">{d.title}</h3>
              <span className="flex items-center gap-1 text-sm text-slate-500"><CalendarDays className="h-3.5 w-3.5" aria-hidden />{format(parseISO(d.date), 'EEE d MMM')}</span>
              {d.weather && <span className="flex items-center gap-1 text-sm text-slate-500"><CloudSun className="h-3.5 w-3.5" aria-hidden />{d.weather}</span>}
            </div>
            <ul className="mt-2 space-y-2 border-l-2 border-slate-100 pl-4">
              {d.items.map((item, i) => (
                <li key={i} className="text-sm">
                  <span className="mr-2 inline-block min-w-20 text-xs font-semibold tracking-wide text-slate-500 uppercase">{item.when}</span>
                  {item.experienceId ? <ExperienceItem item={item} guests={guests} /> : <span className="text-slate-700">{item.text}</span>}
                </li>
              ))}
            </ul>
          </li>
        ))}
      </ol>
      <p className="mt-4 text-xs text-slate-500">
        {ai ? 'Planned with AI from your dates, the forecast and experiences running during your stay. Check opening times before you go.' : 'Ideas based on your dates, the forecast and experiences running during your stay.'}
        {p.truncated && ' Covers the first days of your stay.'}
      </p>
    </section>
  );
}

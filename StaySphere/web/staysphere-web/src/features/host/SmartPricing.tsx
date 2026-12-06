import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { ArrowLeft, TrendingDown, TrendingUp, Wand2 } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router';
import { format, parseISO } from 'date-fns';
import { api, ApiError } from '@/api/client';
import type { PricingSuggestion } from '@/api/types';
import { ErrorState, PageHeader, Skeleton } from '@/components/ui';
import { money } from '@/lib/format';
import { toast } from '@/lib/toast';

function Impact({ value }: { value: number }) {
  if (value === 0) return <span className="text-xs text-slate-400">info</span>;
  const up = value > 0;
  return (
    <span className={clsx('inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-xs font-semibold', up ? 'bg-emerald-50 text-emerald-700' : 'bg-amber-50 text-amber-800')}>
      {up ? <TrendingUp className="h-3 w-3" aria-hidden /> : <TrendingDown className="h-3 w-3" aria-hidden />}{up ? '+' : ''}{value}%
    </span>
  );
}

/** Smart pricing for one listing: an explained suggestion the host can apply (or adjust first). Nothing changes automatically. */
export function SmartPricingPage() {
  const { id } = useParams();
  const qc = useQueryClient();
  const suggestion = useQuery({ queryKey: ['host', 'pricing', id], queryFn: () => api<PricingSuggestion>(`/host/properties/${id}/pricing-suggestion`) });
  const [base, setBase] = useState('');
  const [weekend, setWeekend] = useState('');
  // Pre-fill with the suggestion once per listing; after that the form keeps what the host chose (including after applying,
  // when the suggestion is recalculated from the new price).
  const filledFor = useRef<string | null>(null);
  useEffect(() => {
    if (!suggestion.data || filledFor.current === id) return;
    filledFor.current = id ?? null;
    setBase(String(suggestion.data.suggestedBasePrice));
    setWeekend(String(suggestion.data.suggestedWeekendAdjustmentPercent));
  }, [suggestion.data, id]);
  const apply = useMutation({
    mutationFn: () => api<PricingSuggestion>(`/host/properties/${id}/pricing-suggestion/apply`, { method: 'POST', body: { basePrice: Number(base), weekendAdjustmentPercent: Number(weekend) } }),
    onSuccess: (s) => { qc.setQueryData(['host', 'pricing', id], s); void qc.invalidateQueries({ queryKey: ['host', 'properties'] }); toast.success(`Nightly price set to ${money(s.currentBasePrice, s.currency)}`); },
    onError: (e) => toast.error(e instanceof ApiError ? e.message : 'Could not update the price'),
  });

  if (suggestion.isLoading) return <Skeleton className="h-96" />;
  if (suggestion.isError) return <ErrorState error={suggestion.error} onRetry={() => suggestion.refetch()} />;
  const s = suggestion.data!;
  const change = s.currentBasePrice === 0 ? 0 : Math.round(((s.suggestedBasePrice - s.currentBasePrice) / s.currentBasePrice) * 100);
  const unchanged = Number(base) === s.currentBasePrice && Number(weekend) === s.currentWeekendAdjustmentPercent;
  const prices = s.calendar.filter((d) => d.suggested != null).map((d) => d.suggested!);
  const [lo, hi] = [Math.min(...prices), Math.max(...prices)];

  return (
    <section className="max-w-5xl">
      <Link to="/host/properties" className="mb-2 inline-flex items-center gap-1 text-sm text-slate-600 hover:underline"><ArrowLeft className="h-4 w-4" /> Listings</Link>
      <PageHeader title="Smart pricing" subtitle={`${s.title}: a suggestion based on similar places nearby, demand and your bookings. Nothing changes until you apply it.`} />

      <div className="grid gap-6 lg:grid-cols-[1fr_340px]">
        <div className="card p-6">
          <div className="flex flex-wrap items-end gap-8">
            <div><p className="text-sm text-slate-500">Your price</p><p className="text-3xl font-semibold">{money(s.currentBasePrice, s.currency)}</p></div>
            <div>
              <p className="text-sm text-slate-500">Suggested</p>
              <p className="text-3xl font-semibold text-brand-700">{money(s.suggestedBasePrice, s.currency)}
                {change !== 0 && <span className="ml-2 align-middle text-base"><Impact value={change} /></span>}</p>
            </div>
            <p className="text-sm text-slate-500">Confidence: <span className="font-medium text-slate-800">{s.confidence}</span> · {s.comparableCount} similar listing{s.comparableCount === 1 ? '' : 's'}</p>
          </div>
          <h2 className="mt-6 mb-2 font-semibold">Why</h2>
          <ul className="divide-y divide-slate-100">
            {s.factors.map((f) => (
              <li key={f.label} className="flex items-start justify-between gap-4 py-2.5 text-sm">
                <div><p className="font-medium">{f.label}</p><p className="text-slate-600">{f.explanation}</p></div>
                <Impact value={f.impactPercent} />
              </li>
            ))}
          </ul>
        </div>

        <form className="card h-fit space-y-4 p-6" onSubmit={(e) => { e.preventDefault(); apply.mutate(); }}>
          <h2 className="flex items-center gap-2 font-semibold"><Wand2 className="h-4 w-4" /> Apply</h2>
          <label className="block text-sm font-medium">Nightly price ({s.currency})
            <input type="number" min={1} step="1" className="input mt-1" value={base} onChange={(e) => setBase(e.target.value)} required />
          </label>
          <label className="block text-sm font-medium">Weekend adjustment (%)
            <input type="number" min={-50} max={200} step="1" className="input mt-1" value={weekend} onChange={(e) => setWeekend(e.target.value)} required />
          </label>
          <p className="text-xs text-slate-500">Fridays and Saturdays get the adjustment. Cleaning fee, discounts and minimum nights stay as they are.</p>
          <button className="btn-primary w-full justify-center" disabled={apply.isPending || unchanged || !(Number(base) > 0)}>
            {apply.isPending ? 'Saving…' : unchanged ? 'Already applied' : 'Apply price'}
          </button>
        </form>
      </div>

      <h2 className="mt-8 mb-1 font-semibold">Next 60 nights</h2>
      <p className="mb-3 text-sm text-slate-600">Suggested prices with this base: weekends follow your adjustment and unbooked nights in the next week get a last-minute discount.</p>
      <ol className="grid grid-cols-4 gap-1.5 sm:grid-cols-7 lg:grid-cols-10" aria-label="Suggested nightly prices">
        {s.calendar.map((d) => {
          const heat = d.suggested == null || hi === lo ? 0 : (d.suggested - lo) / (hi - lo);
          return (
            <li key={d.date} title={d.note ?? undefined}
              className={clsx('rounded-lg p-1.5 text-center text-xs', d.booked ? 'bg-slate-100 text-slate-400' : 'text-slate-900')}
              style={d.booked ? undefined : { backgroundColor: `rgba(13, 148, 136, ${0.08 + heat * 0.32})` }}>
              <span className="block text-[10px] text-slate-500">{format(parseISO(d.date), 'EEE d MMM')}</span>
              <span className="font-semibold">{d.booked ? 'Booked' : money(d.suggested!, s.currency, true)}</span>
            </li>
          );
        })}
      </ol>
    </section>
  );
}

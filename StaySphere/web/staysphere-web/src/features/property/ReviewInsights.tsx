import { useQuery } from '@tanstack/react-query';
import { Info, Sparkles, ThumbsUp } from 'lucide-react';
import { api } from '@/api/client';
import type { ReviewInsights as Insights } from '@/api/types';

/** "What guests say": the review digest. Hidden until the listing has enough reviews and the digest has been built. */
export function ReviewInsights({ propertyId }: { propertyId: string }) {
  const insights = useQuery({
    queryKey: ['reviews', propertyId, 'insights'],
    queryFn: async () => (await api<Insights | undefined>(`/properties/${propertyId}/reviews/insights`)) ?? null, // 204 → nothing yet
  });
  const d = insights.data;
  if (!d) return null; // loading, error or not built yet: the reviews below still show
  const ai = d.engine !== 'Rules';

  return (
    <div className="mb-8 rounded-2xl border border-slate-200 bg-slate-50 p-5" aria-labelledby="what-guests-say">
      <h3 id="what-guests-say" className="flex items-center gap-2 font-semibold">
        <Sparkles className="h-4 w-4 text-brand-600" aria-hidden /> What guests say
      </h3>
      <p className="mt-2 text-slate-700">{d.summary}</p>
      <div className="mt-4 grid gap-4 sm:grid-cols-2">
        {d.highlights.length > 0 && (
          <div>
            <p className="mb-1 text-xs font-semibold tracking-wide text-slate-500 uppercase">Guests love</p>
            <ul className="space-y-1 text-sm">{d.highlights.map((h) => <li key={h} className="flex gap-2"><ThumbsUp className="mt-0.5 h-4 w-4 shrink-0 text-emerald-600" aria-hidden />{h}</li>)}</ul>
          </div>
        )}
        {d.considerations.length > 0 && (
          <div>
            <p className="mb-1 text-xs font-semibold tracking-wide text-slate-500 uppercase">Worth knowing</p>
            <ul className="space-y-1 text-sm">{d.considerations.map((c) => <li key={c} className="flex gap-2"><Info className="mt-0.5 h-4 w-4 shrink-0 text-amber-600" aria-hidden />{c}</li>)}</ul>
          </div>
        )}
      </div>
      {d.tags.length > 0 && (
        <div className="mt-4 flex flex-wrap gap-2">
          {d.tags.map((t) => <span key={t.code} className="rounded-full bg-white px-2.5 py-0.5 text-xs text-slate-700 ring-1 ring-slate-200">{t.label}</span>)}
        </div>
      )}
      <p className="mt-3 text-xs text-slate-500">
        {ai ? 'AI summary' : 'Summary'} of {d.reviewCount} reviews{ai ? '. It can be imperfect, so the full reviews are below.' : '.'}
      </p>
    </div>
  );
}

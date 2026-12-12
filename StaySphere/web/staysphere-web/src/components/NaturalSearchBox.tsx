import { useMutation } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { ArrowRight, Loader2, Sparkles, X } from 'lucide-react';
import { useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { api, ApiError, toQuery } from '@/api/client';
import type { InterpretedSearch } from '@/api/types';
import { toast } from '@/lib/toast';

/** What the search page shows after a plain-language search (passed in navigation state). */
export interface UnderstoodState { understood: string[]; engine: string; query: string }

const EXAMPLES = [
  'Quiet flat in Lisbon for 4 under €150 with parking, first week of June',
  'Cabin with a hot tub for 2, next weekend',
  'Pet-friendly villa with a pool, best rated',
];

/** Turns an interpreted search into the URL the search page already understands. */
export function searchUrl(r: InterpretedSearch): string {
  return `/search${toQuery({
    location: r.location, checkIn: r.checkIn, checkOut: r.checkOut, guests: r.guests, minPrice: r.minPrice, maxPrice: r.maxPrice,
    propertyTypes: r.propertyTypes, amenities: r.amenities, tags: r.tags ?? undefined, bedrooms: r.bedrooms, petsAllowed: r.petsAllowed || undefined,
    instantBook: r.instantBook || undefined, sort: r.sort === 'Recommended' ? undefined : r.sort,
  })}`;
}

export function NaturalSearchBox({ variant = 'hero' }: { variant?: 'hero' | 'compact' }) {
  const navigate = useNavigate();
  const [text, setText] = useState('');
  const interpret = useMutation({
    mutationFn: (query: string) => api<InterpretedSearch>('/search/interpret', { method: 'POST', body: { query } }),
    onSuccess: (r, query) => {
      if (r.understood.length === 0) { toast.info("I couldn't pick out any details. Try mentioning a place, dates, guests or a budget."); return; }
      const state: UnderstoodState = { understood: r.understood, engine: r.engine, query };
      navigate(searchUrl(r), { state });
    },
    onError: (e) => toast.error(e instanceof ApiError ? e.message : 'Could not understand that search. Please try again.'),
  });
  const submit = () => { const q = text.trim(); if (q) interpret.mutate(q); };
  const hero = variant === 'hero';

  return (
    <div className={clsx('w-full', hero ? 'max-w-3xl' : 'max-w-2xl')}>
      <form className={clsx('focus-ring-within flex items-center gap-2 rounded-full border bg-white pl-4 shadow-sm', hero ? 'border-white/40 py-1.5 pr-1.5' : 'border-slate-200 py-1 pr-1')}
        onSubmit={(e) => { e.preventDefault(); submit(); }} role="search">
        <Sparkles className="h-5 w-5 shrink-0 text-brand-600" aria-hidden />
        <input className="min-w-0 flex-1 bg-transparent py-2 text-sm text-slate-900 outline-none placeholder:text-slate-500"
          aria-label="Describe your trip" maxLength={300} value={text} onChange={(e) => setText(e.target.value)}
          placeholder={hero ? 'Or describe your trip: "cabin for 4 near Porto under €120, first week of June"' : 'Describe your trip…'} />
        <button className="btn-primary !rounded-full !px-4" disabled={!text.trim() || interpret.isPending} aria-label="Search with description">
          {interpret.isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : <ArrowRight className="h-4 w-4" />}
        </button>
      </form>
      {hero && (
        <div className="mt-3 flex flex-wrap gap-2 text-xs">
          {EXAMPLES.map((ex) => (
            <button key={ex} type="button" className="rounded-full bg-white/15 px-3 py-1 text-white/90 hover:bg-white/25" onClick={() => { setText(ex); interpret.mutate(ex); }}>
              {ex}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}

/** "Searching for: Lisbon · 4 guests · …" after a plain-language search; the regular filters stay editable. */
export function UnderstoodBanner() {
  const location = useLocation();
  const navigate = useNavigate();
  const state = location.state as UnderstoodState | null;
  if (!state?.understood?.length) return null;
  return (
    <div className="container-page mt-4" role="status">
      <div className="flex flex-wrap items-center gap-2 rounded-2xl border border-brand-100 bg-brand-50 px-4 py-3 text-sm">
        <Sparkles className="h-4 w-4 text-brand-600" aria-hidden />
        <span className="font-medium">Searching for:</span>
        {state.understood.map((c) => <span key={c} className="rounded-full bg-white px-2.5 py-0.5 text-slate-700 shadow-sm">{c}</span>)}
        <span className="text-xs text-slate-500">Not quite right? Adjust the filters below.</span>
        <button className="ml-auto rounded-full p-1 hover:bg-white" aria-label="Dismiss" onClick={() => navigate(location.pathname + location.search, { replace: true, state: null })}>
          <X className="h-4 w-4" />
        </button>
      </div>
    </div>
  );
}

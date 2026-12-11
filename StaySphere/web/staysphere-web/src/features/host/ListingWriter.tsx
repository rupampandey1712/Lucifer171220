import { useMutation } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { AlertTriangle, Sparkles } from 'lucide-react';
import { useState } from 'react';
import { api } from '@/api/client';
import type { ListingDraft } from '@/api/types';
import { Badge, Spinner } from '@/components/ui';
import { toast } from '@/lib/toast';

const TONES = [
  { value: 'Warm', hint: 'Friendly and personal' },
  { value: 'Professional', hint: 'Clear and polished' },
  { value: 'Lively', hint: 'Upbeat and playful' },
] as const;

/**
 * AI listing writer: drafts a title and description from the listing's saved facts and the host's notes. Nothing is
 * saved until the host applies it, and warnings point out claims the listing's facts don't back up.
 */
export function ListingWriterPanel({ propertyId, onApply }: { propertyId: string; onApply: (c: { title?: string; description?: string }) => void }) {
  const [notes, setNotes] = useState('');
  const [tone, setTone] = useState<(typeof TONES)[number]['value']>('Warm');
  const [draft, setDraft] = useState<ListingDraft | null>(null);

  const write = useMutation({
    mutationFn: () => api<ListingDraft>(`/host/properties/${propertyId}/listing-writer`, { method: 'POST', body: { notes: notes.trim() || null, tone } }),
    onSuccess: setDraft,
    onError: (e) => toast.error((e as Error).message),
  });

  const apply = (c: { title?: string; description?: string }, what: string) => {
    onApply(c);
    toast.success(`${what} added: edit it as much as you like`);
  };

  return (
    <section className="card mb-6 p-5" aria-labelledby="writer-title">
      <h2 id="writer-title" className="flex items-center gap-2 font-semibold"><Sparkles className="h-5 w-5 text-brand-600" /> Write it for me</h2>
      <p className="mt-1 text-sm text-slate-600">We draft a title and description from your listing's details: type, rooms, amenities and house rules. Add anything special in your own words.</p>
      <form className="mt-4 space-y-3" onSubmit={(e) => { e.preventDefault(); write.mutate(); }}>
        <div>
          <label className="label" htmlFor="writer-notes">What makes your place special? (optional)</label>
          <textarea id="writer-notes" className="input" rows={3} maxLength={1000} value={notes} onChange={(e) => setNotes(e.target.value)}
            placeholder="e.g. sunny balcony with views over the rooftops, five minutes from the tram, quiet street" />
        </div>
        <fieldset>
          <legend className="label">Tone</legend>
          <div className="flex flex-wrap gap-2">
            {TONES.map((t) => (
              <label key={t.value} className={clsx('cursor-pointer rounded-full border px-3 py-1.5 text-sm', tone === t.value ? 'border-slate-900 bg-slate-900 text-white' : 'border-slate-300 hover:border-slate-500')} title={t.hint}>
                <input type="radio" name="tone" value={t.value} className="sr-only" checked={tone === t.value} onChange={() => setTone(t.value)} />{t.value}
              </label>
            ))}
          </div>
        </fieldset>
        <button className="btn-primary" disabled={write.isPending}>
          {write.isPending ? <><Spinner /> Writing…</> : <><Sparkles className="h-4 w-4" /> {draft ? 'Write another version' : 'Write a draft'}</>}
        </button>
      </form>

      {draft && (
        <div className="mt-5 space-y-4 border-t border-slate-200 pt-5" aria-live="polite">
          <div className="flex items-center justify-between gap-2 text-xs text-slate-500">
            <span>{draft.engine === 'Rules' ? 'Written by the built-in writer' : `Written with ${draft.engine}`} · review before using</span>
            <span>{draft.remainingToday} left today</span>
          </div>
          {draft.warnings.length > 0 && (
            <ul className="space-y-1 rounded-lg bg-amber-50 p-3 text-sm text-amber-900" aria-label="Check before using">
              {draft.warnings.map((w) => <li key={w} className="flex gap-2"><AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />{w}</li>)}
            </ul>
          )}
          <div>
            <p className="text-sm font-medium text-slate-500">Title</p>
            <p className="text-lg font-semibold" data-testid="draft-title">{draft.title}</p>
          </div>
          <div>
            <p className="text-sm font-medium text-slate-500">Description</p>
            <p className="whitespace-pre-line text-slate-800" data-testid="draft-description">{draft.description}</p>
          </div>
          {draft.highlights.length > 0 && (
            <div className="flex flex-wrap gap-2" aria-label="Highlights">{draft.highlights.map((h) => <Badge key={h} tone="brand">{h}</Badge>)}</div>
          )}
          <div className="flex flex-wrap gap-2">
            <button type="button" className="btn-primary" onClick={() => apply({ title: draft.title, description: draft.description }, 'Title and description')}>Use both</button>
            <button type="button" className="btn-secondary" onClick={() => apply({ title: draft.title }, 'Title')}>Use title</button>
            <button type="button" className="btn-secondary" onClick={() => apply({ description: draft.description }, 'Description')}>Use description</button>
          </div>
        </div>
      )}
    </section>
  );
}

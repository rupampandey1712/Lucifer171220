import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { Bell, BellOff, TrendingDown } from 'lucide-react';
import { useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { api, toQuery } from '@/api/client';
import type { PriceAlert } from '@/api/types';
import { Badge, EmptyState, ErrorState, Modal, PageHeader, PageLoader, SafeImg, Spinner } from '@/components/ui';
import { useAuthStore } from '@/lib/auth-store';
import { dateTime, money, stayLabel } from '@/lib/format';
import { toast } from '@/lib/toast';

const KEY = ['price-alerts'];

/** How far below the saved price the current total is, as a whole percentage (0 when it isn't lower). */
export function dropPercent(a: Pick<PriceAlert, 'baselineTotal' | 'currentTotal'>) {
  return a.currentTotal < a.baselineTotal ? Math.round((1 - a.currentTotal / a.baselineTotal) * 100) : 0;
}

/** "Watch price" next to Reserve: one click to watch these dates, with an optional target total. */
export function WatchPriceButton({ propertyId, checkIn, checkOut, guests, total, currency }: {
  propertyId: string; checkIn: string; checkOut: string; guests: number; total?: number; currency: string;
}) {
  const user = useAuthStore((s) => s.user);
  const navigate = useNavigate();
  const location = useLocation();
  const qc = useQueryClient();
  const [open, setOpen] = useState(false);
  const [target, setTarget] = useState('');
  const alerts = useQuery({ queryKey: KEY, queryFn: () => api<PriceAlert[]>('/price-alerts'), enabled: !!user });
  const watching = alerts.data?.find((a) => a.propertyId === propertyId && a.checkIn === checkIn && a.checkOut === checkOut && a.status === 'Active');

  const create = useMutation({
    mutationFn: () => api<PriceAlert>('/price-alerts', { method: 'POST', body: { propertyId, checkIn, checkOut, guests, targetTotal: target ? Number(target) : null } }),
    onSuccess: () => { toast.success("We'll tell you if the price drops or these dates open up."); setOpen(false); setTarget(''); qc.invalidateQueries({ queryKey: KEY }); },
    onError: (e) => toast.error((e as Error).message),
  });
  const remove = useMutation({
    mutationFn: (id: string) => api(`/price-alerts/${id}`, { method: 'DELETE' }),
    onSuccess: () => { toast.success('Stopped watching this stay'); qc.invalidateQueries({ queryKey: KEY }); },
    onError: (e) => toast.error((e as Error).message),
  });

  const onClick = () => {
    if (!user) return navigate(`/login?returnTo=${encodeURIComponent(location.pathname + location.search)}`);
    if (watching) return remove.mutate(watching.id);
    setOpen(true);
  };

  return (
    <>
      <button type="button" className="btn-ghost mt-2 w-full text-sm" onClick={onClick} disabled={remove.isPending} aria-pressed={!!watching}>
        {watching ? <><BellOff className="h-4 w-4" /> Watching the price · stop</> : <><Bell className="h-4 w-4" /> Watch price for these dates</>}
      </button>
      <Modal open={open} onClose={() => setOpen(false)} title="Watch this price">
        <p className="text-slate-700">
          We check {stayLabel(checkIn, checkOut)} regularly and email you when the total drops by 5% or more{total ? <> from <strong>{money(total, currency)}</strong></> : null}, or when unavailable dates open up.
        </p>
        <form className="mt-4" onSubmit={(e) => { e.preventDefault(); create.mutate(); }}>
          <label className="label" htmlFor="target-total">Also tell me when it's below (optional)</label>
          <input id="target-total" type="number" inputMode="decimal" min={1} step="0.01" max={total ? total - 0.01 : undefined} className="input"
            placeholder={total ? `e.g. ${Math.floor(total * 0.9)}` : ''} value={target} onChange={(e) => setTarget(e.target.value)} />
          <div className="mt-5 flex justify-end gap-3">
            <button type="button" className="btn-secondary" onClick={() => setOpen(false)}>Cancel</button>
            <button className="btn-primary" disabled={create.isPending}>{create.isPending && <Spinner className="h-4 w-4" />} Watch price</button>
          </div>
        </form>
      </Modal>
    </>
  );
}

export function PriceAlertsPage() {
  const qc = useQueryClient();
  const alerts = useQuery({ queryKey: KEY, queryFn: () => api<PriceAlert[]>('/price-alerts') });
  const remove = useMutation({
    mutationFn: (id: string) => api(`/price-alerts/${id}`, { method: 'DELETE' }),
    onSuccess: () => qc.invalidateQueries({ queryKey: KEY }),
    onError: (e) => toast.error((e as Error).message),
  });

  return (
    <div className="container-page max-w-3xl py-10">
      <PageHeader title="Price alerts" subtitle="Stays you're watching. We email you when the price drops or the dates open up." />
      {alerts.isLoading ? <PageLoader /> : alerts.isError ? <ErrorState error={alerts.error} onRetry={() => alerts.refetch()} /> : alerts.data!.length === 0 ? (
        <EmptyState icon={<Bell className="h-8 w-8" />} title="No price alerts yet"
          description="Pick dates on any listing and choose “Watch price for these dates”." action={<Link to="/search" className="btn-primary">Find a stay</Link>} />
      ) : (
        <ul className="space-y-4">
          {alerts.data!.map((a) => {
            const drop = dropPercent(a);
            const active = a.status === 'Active';
            return (
              <li key={a.id} className={clsx('card flex gap-4 p-4', !active && 'opacity-70')}>
                <SafeImg src={a.propertyImageUrl ?? undefined} alt="" className="h-20 w-28 shrink-0 rounded-xl object-cover" />
                <div className="min-w-0 flex-1">
                  <div className="flex items-start justify-between gap-2">
                    <Link to={`/property/${a.propertyId}${toQuery({ checkIn: a.checkIn, checkOut: a.checkOut, guests: a.guests })}`} className="truncate font-semibold hover:underline">{a.propertyTitle}</Link>
                    {!active ? <Badge tone="slate">{a.status === 'Expired' ? 'Past dates' : 'No longer bookable'}</Badge>
                      : !a.available ? <Badge tone="amber">Unavailable</Badge>
                      : drop > 0 ? <Badge tone="green"><TrendingDown className="mr-1 inline h-3 w-3" />{drop}% lower</Badge> : null}
                  </div>
                  <p className="text-sm text-slate-600">{a.city} · {stayLabel(a.checkIn, a.checkOut)} · {a.guests} guest{a.guests === 1 ? '' : 's'}</p>
                  <p className="mt-1 text-sm">
                    Now <strong>{money(a.currentTotal, a.currency)}</strong>
                    <span className="text-slate-500"> · when you started {money(a.baselineTotal, a.currency)}{a.lowestTotal < a.baselineTotal ? ` · lowest ${money(a.lowestTotal, a.currency)}` : ''}{a.targetTotal ? ` · target ${money(a.targetTotal, a.currency)}` : ''}</span>
                  </p>
                  <div className="mt-2 flex items-center justify-between gap-2">
                    <span className="text-xs text-slate-500">Checked {dateTime(a.lastCheckedAt)}</span>
                    <button className="btn-ghost !px-2 text-sm text-red-700" disabled={remove.isPending} onClick={() => remove.mutate(a.id)} aria-label={`Remove alert for ${a.propertyTitle}`}>Remove</button>
                  </div>
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

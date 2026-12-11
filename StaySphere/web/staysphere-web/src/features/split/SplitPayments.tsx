import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CreditCard, Lock, Plus, Users, X } from 'lucide-react';
import { useState } from 'react';
import { Link } from 'react-router';
import { api } from '@/api/client';
import type { MySplitShare, ReservationDto, SplitPayment } from '@/api/types';
import { EmptyState, ErrorState, PageHeader, PageLoader, SafeImg, Skeleton, Spinner, StatusBadge } from '@/components/ui';
import { tokenizeTestCard } from '@/lib/tokenize';
import { money, prettyDate, stayLabel } from '@/lib/format';
import { toast } from '@/lib/toast';

export const MAX_FRIENDS = 9;
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

/** Mirrors the server's even split (rounded down to the cent; the organizer covers the remainder). Display only. */
export function estimateShare(total: number, friends: number) {
  return Math.floor((total / (friends + 1)) * 100) / 100;
}

/** "Split the cost" on a trip: invite friends, then follow who paid. */
export function SplitCostSection({ reservation: r }: { reservation: ReservationDto }) {
  const qc = useQueryClient();
  const key = ['split', r.id];
  const split = useQuery({ queryKey: key, queryFn: async () => (await api<SplitPayment>(`/reservations/${r.id}/split`)) ?? null });
  const [emails, setEmails] = useState<string[]>([]);
  const [draft, setDraft] = useState('');

  const create = useMutation({
    mutationFn: () => api<SplitPayment>(`/reservations/${r.id}/split`, { method: 'POST', body: { emails } }),
    onSuccess: (s) => { qc.setQueryData(key, s); toast.success('Invitations sent'); setEmails([]); },
    onError: (e) => toast.error((e as Error).message),
  });
  const withdraw = useMutation({
    mutationFn: (shareId: string) => api<SplitPayment>(`/reservations/${r.id}/split/shares/${shareId}`, { method: 'DELETE' }),
    onSuccess: (s) => { qc.setQueryData(key, s); toast.success('Invitation withdrawn'); },
    onError: (e) => toast.error((e as Error).message),
  });

  const canCreate = r.status === 'Confirmed' && r.checkOut >= new Date().toISOString().slice(0, 10);
  if (split.isLoading) return <Skeleton className="h-32" />;
  if (split.isError) return <ErrorState error={split.error} onRetry={() => split.refetch()} />;
  const s = split.data;
  if (!s && !canCreate) return null;

  const add = () => {
    const email = draft.trim().toLowerCase();
    if (!EMAIL.test(email)) return toast.error('Enter a valid email address.');
    if (emails.includes(email)) return toast.error('Already added.');
    setEmails([...emails, email]);
    setDraft('');
  };

  return (
    <section className="card p-6" aria-labelledby="split-heading">
      <h2 id="split-heading" className="flex items-center gap-2 text-lg font-semibold"><Users className="h-5 w-5 text-brand-700" /> Split the cost</h2>
      {!s ? (
        <>
          <p className="mt-1 text-sm text-slate-600">
            Travelling with friends? Invite them to pay their part. Your booking is already paid and stays confirmed — as each friend pays,
            their share comes back to your card.
          </p>
          <form className="mt-4 flex gap-2" onSubmit={(e) => { e.preventDefault(); add(); }}>
            <label className="sr-only" htmlFor="split-email">Friend's email</label>
            <input id="split-email" type="email" className="input" placeholder="friend@example.com" value={draft} onChange={(e) => setDraft(e.target.value)}
              disabled={emails.length >= MAX_FRIENDS} />
            <button className="btn-secondary shrink-0" disabled={emails.length >= MAX_FRIENDS || !draft.trim()}><Plus className="h-4 w-4" /> Add</button>
          </form>
          {emails.length > 0 && (
            <>
              <ul className="mt-3 flex flex-wrap gap-2" aria-label="Friends to invite">
                {emails.map((e) => (
                  <li key={e} className="flex items-center gap-1 rounded-full bg-slate-100 py-1 pl-3 pr-1 text-sm">
                    {e}
                    <button type="button" className="rounded-full p-1 hover:bg-slate-200" aria-label={`Remove ${e}`} onClick={() => setEmails(emails.filter((x) => x !== e))}><X className="h-3 w-3" /></button>
                  </li>
                ))}
              </ul>
              <p className="mt-3 text-sm text-slate-700">
                {emails.length + 1} people · about <strong>{money(estimateShare(r.totalAmount, emails.length), r.currency)}</strong> each
              </p>
              <button className="btn-primary mt-4" disabled={create.isPending} onClick={() => create.mutate()}>
                {create.isPending && <Spinner className="h-4 w-4" />} Invite {emails.length} {emails.length === 1 ? 'friend' : 'friends'}
              </button>
            </>
          )}
        </>
      ) : (
        <>
          <dl className="mt-4 grid grid-cols-3 gap-3 text-center">
            <div className="rounded-xl bg-slate-50 p-3"><dt className="text-xs text-slate-500">Your share</dt><dd className="font-semibold">{money(s.organizerAmount, s.currency)}</dd></div>
            <div className="rounded-xl bg-slate-50 p-3"><dt className="text-xs text-slate-500">Friends paid</dt><dd className="font-semibold">{money(s.collectedAmount, s.currency)}</dd></div>
            <div className="rounded-xl bg-slate-50 p-3"><dt className="text-xs text-slate-500">Back to you</dt><dd className="font-semibold text-emerald-700">{money(s.reimbursedAmount, s.currency)}</dd></div>
          </dl>
          <ul className="mt-4 divide-y divide-slate-100">
            {s.shares.map((x) => (
              <li key={x.id} className="flex flex-wrap items-center justify-between gap-2 py-3">
                <span className="min-w-0 truncate text-sm">{x.email}</span>
                <span className="flex items-center gap-3">
                  <span className="text-sm font-medium">{money(x.amount, s.currency)}</span>
                  <StatusBadge status={x.status === 'Invited' ? 'Pending' : x.status} />
                  {s.canChange && x.status === 'Invited' && (
                    <button className="btn-ghost !px-2 text-sm text-red-700" disabled={withdraw.isPending} onClick={() => withdraw.mutate(x.id)}>Withdraw</button>
                  )}
                </span>
              </li>
            ))}
          </ul>
          <p className="mt-2 text-xs text-slate-500">If the trip is cancelled, the refund is shared in proportion to what everyone paid.</p>
        </>
      )}
    </section>
  );
}

/** Shares friends asked me to pay. */
export function SplitSharesPage() {
  const shares = useQuery({ queryKey: ['split-shares'], queryFn: () => api<MySplitShare[]>('/split-shares') });
  return (
    <div className="container-page max-w-3xl py-10">
      <PageHeader title="Split payments" subtitle="Trips friends booked and asked you to chip in for." />
      {shares.isLoading ? <PageLoader /> : shares.isError ? <ErrorState error={shares.error} onRetry={() => shares.refetch()} /> : shares.data!.length === 0 ? (
        <EmptyState icon={<Users className="h-8 w-8" />} title="Nothing to pay" description="When a friend splits a trip with you, it shows up here." action={<Link to="/search" className="btn-primary">Find a stay</Link>} />
      ) : (
        <ul className="space-y-4">{shares.data!.map((s) => <ShareCard key={s.shareId} share={s} />)}</ul>
      )}
    </div>
  );
}

function ShareCard({ share: s }: { share: MySplitShare }) {
  const qc = useQueryClient();
  const [card, setCard] = useState('4242 4242 4242 4242');
  const [open, setOpen] = useState(false);
  const pay = useMutation({
    mutationFn: () => api<MySplitShare>(`/split-shares/${s.shareId}/pay`, { method: 'POST', body: { paymentMethodToken: tokenizeTestCard(card) } }),
    onSuccess: (r) => {
      toast.success(r.status === 'Paid' ? 'Paid — thanks for chipping in!' : 'Payment submitted — waiting for confirmation.');
      setOpen(false);
      qc.invalidateQueries({ queryKey: ['split-shares'] });
    },
    onError: (e) => { toast.error((e as Error).message); qc.invalidateQueries({ queryKey: ['split-shares'] }); },
  });

  return (
    <li className="card overflow-hidden">
      <div className="flex gap-4 p-4">
        <SafeImg src={s.propertyImageUrl ?? undefined} alt="" className="h-20 w-28 shrink-0 rounded-xl object-cover" />
        <div className="min-w-0 flex-1">
          <div className="flex items-start justify-between gap-2">
            <p className="truncate font-semibold">{s.propertyTitle}</p>
            <StatusBadge status={s.status === 'Invited' ? 'Pending' : s.status} />
          </div>
          <p className="text-sm text-slate-600">{s.city} · {stayLabel(s.checkIn, s.checkOut)}</p>
          <p className="mt-1 text-sm">{s.organizerName.split(' ')[0]} asked you for <strong>{money(s.amount, s.currency)}</strong></p>
          {s.status === 'Paid' && s.paidAt && <p className="text-xs text-slate-500">Paid {prettyDate(s.paidAt.slice(0, 10))}{s.cardLast4 ? ` with •••• ${s.cardLast4}` : ''}</p>}
          {s.status === 'Refunded' && <p className="text-xs text-emerald-700">The trip was cancelled and your part was refunded.</p>}
          {s.status === 'Processing' && <p className="text-xs text-slate-500">Waiting for your bank to confirm…</p>}
          {s.status === 'Invited' && s.failureReason && <p role="alert" className="text-xs text-red-700">Last attempt failed: {s.failureReason}</p>}
        </div>
      </div>
      {s.status === 'Invited' && (
        <div className="border-t border-slate-100 bg-slate-50/60 p-4">
          {!open ? (
            <button className="btn-accent w-full" onClick={() => setOpen(true)}><CreditCard className="h-4 w-4" /> Pay {money(s.amount, s.currency)}</button>
          ) : (
            <form onSubmit={(e) => { e.preventDefault(); pay.mutate(); }}>
              <label className="label" htmlFor={`card-${s.shareId}`}>Card number</label>
              <input id={`card-${s.shareId}`} className="input font-mono" inputMode="numeric" autoComplete="off" value={card} onChange={(e) => setCard(e.target.value)} />
              <p className="mt-1 text-xs text-slate-500">Test mode — 4242… succeeds, 4000 0000 0000 0002 is declined. Card numbers never leave your browser.</p>
              <div className="mt-3 flex gap-2">
                <button type="button" className="btn-secondary" onClick={() => setOpen(false)}>Cancel</button>
                <button className="btn-accent flex-1" disabled={pay.isPending}>{pay.isPending ? <Spinner className="h-4 w-4" /> : <Lock className="h-4 w-4" />} Pay {money(s.amount, s.currency)}</button>
              </div>
            </form>
          )}
        </div>
      )}
    </li>
  );
}

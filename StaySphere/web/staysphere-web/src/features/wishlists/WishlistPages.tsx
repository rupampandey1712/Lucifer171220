import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { Copy, ListPlus, LogOut, RefreshCw, ThumbsDown, ThumbsUp, Trash2, Users } from 'lucide-react';
import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { api, ApiError } from '@/api/client';
import type { Wishlist, WishlistInvitePreview, WishlistItem, WishlistSummary } from '@/api/types';
import { PropertyCard } from '@/components/PropertyCard';
import { EmptyState, ErrorState, PageHeader, SafeImg, Skeleton } from '@/components/ui';
import { toast } from '@/lib/toast';

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback);

export function WishlistsPage() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [name, setName] = useState('');
  const lists = useQuery({ queryKey: ['wishlists'], queryFn: () => api<WishlistSummary[]>('/wishlists') });
  const create = useMutation({
    mutationFn: () => api<Wishlist>('/wishlists', { method: 'POST', body: { name } }),
    onSuccess: (w) => { void qc.invalidateQueries({ queryKey: ['wishlists'] }); navigate(`/wishlists/${w.id}`); },
    onError: (e) => toast.error(errorText(e, 'Could not create the wishlist')),
  });

  return (
    <div className="container-page py-10">
      <PageHeader title="Group wishlists" subtitle="Plan a trip with friends: share a list, add places and vote on where to stay." />
      <form className="mb-8 flex max-w-xl gap-2" onSubmit={(e) => { e.preventDefault(); if (name.trim()) create.mutate(); }}>
        <input className="input" placeholder="e.g. Lisbon in June" aria-label="New wishlist name" maxLength={80} value={name} onChange={(e) => setName(e.target.value)} />
        <button className="btn-primary shrink-0" disabled={!name.trim() || create.isPending}><ListPlus className="h-4 w-4" /> Create</button>
      </form>
      {lists.isLoading ? <div className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">{Array.from({ length: 3 }, (_, i) => <Skeleton key={i} className="h-48" />)}</div>
        : lists.isError ? <ErrorState error={lists.error} onRetry={() => lists.refetch()} />
        : lists.data!.length === 0 ? <EmptyState icon={<Users className="h-7 w-7" />} title="No group wishlists yet" description="Create one above, then share its invite link with the people you're travelling with." />
        : (
          <div className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
            {lists.data!.map((w) => (
              <Link key={w.id} to={`/wishlists/${w.id}`} className="group block">
                <SafeImg src={w.coverImageUrl ?? undefined} alt="" className="aspect-[4/3] w-full rounded-2xl object-cover transition group-hover:opacity-90" />
                <h2 className="mt-3 font-semibold">{w.name}</h2>
                <p className="text-sm text-slate-600">{w.itemCount} place{w.itemCount === 1 ? '' : 's'} · {w.memberCount} {w.memberCount === 1 ? 'person' : 'people'}{w.isOwner ? '' : ` · by ${w.ownerName}`}</p>
              </Link>
            ))}
          </div>
        )}
    </div>
  );
}

function VoteBar({ wishlistId, item }: { wishlistId: string; item: WishlistItem }) {
  const qc = useQueryClient();
  const vote = useMutation({
    mutationFn: (value: number) => api<Wishlist>(`/wishlists/${wishlistId}/items/${item.property.id}/vote`, { method: 'PUT', body: { value } }),
    onSuccess: (w) => qc.setQueryData(['wishlist', wishlistId], w),
    onError: (e) => toast.error(errorText(e, 'Could not save your vote')),
  });
  const remove = useMutation({
    mutationFn: () => api<Wishlist>(`/wishlists/${wishlistId}/items/${item.property.id}`, { method: 'DELETE' }),
    onSuccess: (w) => qc.setQueryData(['wishlist', wishlistId], w),
    onError: (e) => toast.error(errorText(e, 'Could not remove it')),
  });
  const cast = (v: number) => vote.mutate(item.myVote === v ? 0 : v); // clicking your current vote clears it
  return (
    <div className="mt-2 space-y-1">
      <div className="flex items-center gap-2">
        <button className={clsx('chip !px-2.5', item.myVote === 1 && 'chip-active')} aria-pressed={item.myVote === 1} aria-label={`Like ${item.property.title}`} disabled={vote.isPending} onClick={() => cast(1)}>
          <ThumbsUp className="h-4 w-4" /> {item.up}
        </button>
        <button className={clsx('chip !px-2.5', item.myVote === -1 && 'chip-active')} aria-pressed={item.myVote === -1} aria-label={`Dislike ${item.property.title}`} disabled={vote.isPending} onClick={() => cast(-1)}>
          <ThumbsDown className="h-4 w-4" /> {item.down}
        </button>
        <span className="text-sm font-semibold" aria-label="Score">{item.score > 0 ? `+${item.score}` : item.score}</span>
        {item.canRemove && <button className="btn-ghost ml-auto !p-1.5" aria-label={`Remove ${item.property.title}`} onClick={() => remove.mutate()}><Trash2 className="h-4 w-4" /></button>}
      </div>
      <p className="text-xs text-slate-500">
        Added by {item.addedBy}{item.likedBy.length > 0 && ` · 👍 ${item.likedBy.join(', ')}`}{item.dislikedBy.length > 0 && ` · 👎 ${item.dislikedBy.join(', ')}`}
      </p>
    </div>
  );
}

export function WishlistPage() {
  const { id } = useParams();
  const qc = useQueryClient();
  const navigate = useNavigate();
  // Kept live by the realtime hook: any member's change triggers "WishlistChanged" and this query refetches.
  const list = useQuery({ queryKey: ['wishlist', id], queryFn: () => api<Wishlist>(`/wishlists/${id}`) });
  const rotate = useMutation({
    mutationFn: () => api<Wishlist>(`/wishlists/${id}/invite/rotate`, { method: 'POST', body: {} }),
    onSuccess: (w) => { qc.setQueryData(['wishlist', id], w); toast.success('New invite link created; the old one no longer works'); },
  });
  const leave = useMutation({
    mutationFn: (owner: boolean) => api(owner ? `/wishlists/${id}` : `/wishlists/${id}/members/me`, { method: 'DELETE' }),
    onSuccess: () => { void qc.invalidateQueries({ queryKey: ['wishlists'] }); navigate('/wishlists'); },
    onError: (e) => toast.error(errorText(e, 'Something went wrong')),
  });

  if (list.isLoading) return <div className="container-page py-10"><Skeleton className="h-96" /></div>;
  if (list.isError) return <div className="container-page py-10"><ErrorState error={list.error} onRetry={() => list.refetch()} /></div>;
  const w = list.data!;
  const copy = async () => {
    try { await navigator.clipboard.writeText(w.inviteUrl); toast.success('Invite link copied'); } catch { toast.info(w.inviteUrl); }
  };

  return (
    <div className="container-page py-10">
      <PageHeader title={w.name} subtitle={`${w.members.map((m) => m.displayName.split(' ')[0]).join(', ')} · ranked by your votes`}
        actions={<button className="btn-ghost text-red-700" onClick={() => confirm(w.isOwner ? 'Delete this wishlist for everyone?' : 'Leave this wishlist?') && leave.mutate(w.isOwner)}>
          {w.isOwner ? <><Trash2 className="h-4 w-4" /> Delete</> : <><LogOut className="h-4 w-4" /> Leave</>}</button>} />
      <div className="card mb-8 flex flex-wrap items-center gap-3 p-4">
        <Users className="h-5 w-5 text-brand-700" aria-hidden />
        <span className="text-sm">Invite people with this link (they'll need to sign in):</span>
        <code className="max-w-full truncate rounded bg-slate-100 px-2 py-1 text-xs" aria-label="Invite link">{w.inviteUrl}</code>
        <button className="btn-secondary !py-1.5 text-xs" onClick={copy}><Copy className="h-4 w-4" /> Copy link</button>
        {w.isOwner && <button className="btn-ghost !py-1.5 text-xs" onClick={() => rotate.mutate()} disabled={rotate.isPending}><RefreshCw className="h-4 w-4" /> New link</button>}
      </div>
      {w.items.length === 0 ? (
        <EmptyState icon={<ListPlus className="h-7 w-7" />} title="No places yet" description='Open any listing and choose "Add to group wishlist".'
          action={<Link to="/search" className="btn-primary">Find places</Link>} />
      ) : (
        <ol className="grid gap-x-6 gap-y-10 sm:grid-cols-2 lg:grid-cols-3" aria-label="Places, best voted first">
          {w.items.map((item) => <li key={item.property.id}><PropertyCard property={item.property} /><VoteBar wishlistId={w.id} item={item} /></li>)}
        </ol>
      )}
    </div>
  );
}

export function JoinWishlistPage() {
  const { token } = useParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const preview = useQuery({ queryKey: ['wishlist-invite', token], queryFn: () => api<WishlistInvitePreview>(`/wishlists/invites/${token}`), retry: false });
  const join = useMutation({
    mutationFn: () => api<Wishlist>('/wishlists/join', { method: 'POST', body: { token } }),
    onSuccess: (w) => { void qc.invalidateQueries({ queryKey: ['wishlists'] }); navigate(`/wishlists/${w.id}`, { replace: true }); },
    onError: (e) => toast.error(errorText(e, 'Could not join')),
  });

  return (
    <div className="container-page max-w-lg py-16 text-center">
      {preview.isLoading ? <Skeleton className="h-40" /> : preview.isError ? <ErrorState error={preview.error} /> : (() => {
        const p = preview.data!;
        return (
          <div className="card p-8">
            <Users className="mx-auto h-10 w-10 text-brand-600" aria-hidden />
            <h1 className="mt-3 text-2xl font-semibold">{p.name}</h1>
            <p className="mt-1 text-slate-600">{p.ownerName} invited you to plan together · {p.memberCount} {p.memberCount === 1 ? 'person' : 'people'} · {p.itemCount} place{p.itemCount === 1 ? '' : 's'}</p>
            {p.alreadyMember
              ? <Link to={`/wishlists/${p.id}`} className="btn-primary mt-6 inline-flex">Open wishlist</Link>
              : <button className="btn-primary mt-6" disabled={join.isPending} onClick={() => join.mutate()}>{join.isPending ? 'Joining…' : 'Join wishlist'}</button>}
          </div>
        );
      })()}
    </div>
  );
}

/** "Add to group wishlist" on a listing: pick one of your lists (or create one). */
export function AddToWishlistButton({ propertyId }: { propertyId: string }) {
  const qc = useQueryClient();
  const [open, setOpen] = useState(false);
  const lists = useQuery({ queryKey: ['wishlists'], queryFn: () => api<WishlistSummary[]>('/wishlists'), enabled: open });
  const add = useMutation({
    mutationFn: (id: string) => api<Wishlist>(`/wishlists/${id}/items`, { method: 'POST', body: { propertyId } }),
    onSuccess: (w) => { setOpen(false); qc.setQueryData(['wishlist', w.id], w); void qc.invalidateQueries({ queryKey: ['wishlists'] }); toast.success(`Added to “${w.name}”`); },
    onError: (e) => toast.error(errorText(e, 'Could not add it')),
  });
  return (
    <div className="relative">
      <button className="btn-ghost" aria-expanded={open} aria-haspopup="menu" onClick={() => setOpen((o) => !o)}><ListPlus className="h-4 w-4" /> Group wishlist</button>
      {open && (
        <div role="menu" className="absolute right-0 z-20 mt-2 w-64 rounded-xl border border-slate-200 bg-white p-2 shadow-lg">
          {lists.isLoading ? <Skeleton className="h-16" /> : (lists.data ?? []).length === 0
            ? <p className="p-2 text-sm text-slate-600">No group wishlists yet. <Link to="/wishlists" className="underline">Create one</Link></p>
            : lists.data!.map((w) => <button key={w.id} role="menuitem" className="block w-full rounded-lg px-3 py-2 text-left text-sm hover:bg-slate-50" onClick={() => add.mutate(w.id)}>{w.name}</button>)}
        </div>
      )}
    </div>
  );
}

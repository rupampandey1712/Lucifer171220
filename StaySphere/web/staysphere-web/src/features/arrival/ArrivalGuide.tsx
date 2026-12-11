import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Car, Copy, DoorOpen, Eye, EyeOff, KeyRound, Lock, MapPin, Wifi } from 'lucide-react';
import { useEffect, useState, type ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { api } from '@/api/client';
import type { ArrivalGuide, ArrivalGuideRequest, HostArrivalGuide } from '@/api/types';
import { ErrorState, PageHeader, PageLoader, Spinner } from '@/components/ui';
import { prettyDate } from '@/lib/format';
import { toast } from '@/lib/toast';

function Row({ icon, label, children }: { icon: ReactNode; label: string; children: ReactNode }) {
  return (
    <div className="flex gap-3">
      <span className="mt-0.5 text-slate-500">{icon}</span>
      <div className="min-w-0"><p className="text-sm font-medium text-slate-500">{label}</p><div className="whitespace-pre-line text-slate-800">{children}</div></div>
    </div>
  );
}

function SecretValue({ label, value }: { label: string; value: string }) {
  const [shown, setShown] = useState(false);
  const copy = async () => {
    try { await navigator.clipboard.writeText(value); toast.success(`${label} copied`); } catch { toast.error('Copy failed: select it instead'); }
  };
  return (
    <span className="inline-flex items-center gap-2">
      <code className="rounded bg-slate-100 px-2 py-0.5 font-mono text-base" aria-label={label}>{shown ? value : '••••••'}</code>
      <button type="button" className="btn-ghost !p-1" onClick={() => setShown((s) => !s)} aria-label={shown ? `Hide ${label.toLowerCase()}` : `Show ${label.toLowerCase()}`}>
        {shown ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
      </button>
      <button type="button" className="btn-ghost !p-1" onClick={copy} aria-label={`Copy ${label.toLowerCase()}`}><Copy className="h-4 w-4" /></button>
    </span>
  );
}

/** Guest side of digital check-in, on the trip page: directions a week ahead, the door code from the day before. */
export function ArrivalGuideSection({ reservationId }: { reservationId: string }) {
  const guide = useQuery({
    queryKey: ['arrival-guide', reservationId],
    queryFn: () => api<ArrivalGuide>(`/reservations/${reservationId}/arrival-guide`),
    staleTime: 0,
    gcTime: 0, // never keep door codes in the cache after leaving the page
  });

  return (
    <section id="arrival" className="card p-6" aria-labelledby="arrival-title">
      <h2 id="arrival-title" className="flex items-center gap-2 text-xl font-semibold"><KeyRound className="h-5 w-5" /> Check-in</h2>
      {guide.isPending && <div className="py-6"><Spinner /></div>}
      {guide.isError && <div className="mt-3"><ErrorState error={guide.error} onRetry={() => guide.refetch()} /></div>}
      {guide.data && <ArrivalGuideBody g={guide.data} />}
    </section>
  );
}

function ArrivalGuideBody({ g }: { g: ArrivalGuide }) {
  const address = [g.addressLine, g.city, g.country].filter(Boolean).join(', ');
  const mapUrl = g.latitude != null && g.longitude != null
    ? `https://www.openstreetmap.org/?mlat=${g.latitude}&mlon=${g.longitude}#map=17/${g.latitude}/${g.longitude}`
    : null;

  if (!g.guideVisible) {
    return (
      <p className="mt-3 text-slate-600">
        {g.hostHasGuide
          ? <>Your check-in guide with the address and directions opens on <strong>{prettyDate(g.guideAvailableFrom)}</strong>; the door code follows on {prettyDate(g.secretsAvailableFrom)}.</>
          : <>Your host will share check-in details closer to your stay. Check-in is from {g.checkInTime.slice(0, 5)} in {g.city}.</>}
      </p>
    );
  }

  return (
    <div className="mt-4 space-y-4">
      <Row icon={<MapPin className="h-5 w-5" />} label="Address">
        {address}{mapUrl && <> · <a className="link" href={mapUrl} target="_blank" rel="noreferrer">Open map</a></>}
      </Row>
      <Row icon={<DoorOpen className="h-5 w-5" />} label="Times">Check-in from {g.checkInTime.slice(0, 5)} · checkout by {g.checkOutTime.slice(0, 5)}</Row>
      {g.directions && <Row icon={<MapPin className="h-5 w-5" />} label="Getting there">{g.directions}</Row>}
      {g.parking && <Row icon={<Car className="h-5 w-5" />} label="Parking">{g.parking}</Row>}
      {g.accessInstructions && <Row icon={<KeyRound className="h-5 w-5" />} label="Getting in">{g.accessInstructions}</Row>}
      {g.secretsVisible ? (
        <>
          {g.doorCode && <Row icon={<Lock className="h-5 w-5" />} label="Door code"><SecretValue label="Door code" value={g.doorCode} /></Row>}
          {g.wifiName && (
            <Row icon={<Wifi className="h-5 w-5" />} label="Wi-Fi">
              {g.wifiName}{g.wifiPassword && <> · <SecretValue label="Wi-Fi password" value={g.wifiPassword} /></>}
            </Row>
          )}
        </>
      ) : (
        (g.hostHasGuide) && <p className="rounded-lg bg-slate-50 p-3 text-sm text-slate-600"><Lock className="mr-1 inline h-4 w-4" />The door code and Wi-Fi password appear here on {prettyDate(g.secretsAvailableFrom)}.</p>
      )}
      {!g.hostHasGuide && <p className="text-sm text-slate-500">Your host hasn't added directions yet. Message them if you need help finding the place.</p>}
      {g.houseRules && <Row icon={<DoorOpen className="h-5 w-5" />} label="House rules">{g.houseRules}</Row>}
    </div>
  );
}

const empty: ArrivalGuideRequest = { directions: '', accessInstructions: '', parking: '', wifiName: '', wifiPassword: null, doorCode: null };

/** Host editor for a listing's check-in guide. Codes are encrypted on the server and shown only to confirmed guests. */
export function ArrivalGuideEditorPage() {
  const { id = '' } = useParams();
  const qc = useQueryClient();
  const key = ['host-arrival-guide', id];
  const guide = useQuery({ queryKey: key, queryFn: async () => (await api<HostArrivalGuide | undefined>(`/host/properties/${id}/arrival-guide`)) ?? null, gcTime: 0 });
  const [form, setForm] = useState<ArrivalGuideRequest>(empty);

  useEffect(() => {
    if (guide.isSuccess) {
      const g = guide.data;
      setForm(g
        ? { directions: g.directions ?? '', accessInstructions: g.accessInstructions ?? '', parking: g.parking ?? '', wifiName: g.wifiName ?? '', wifiPassword: g.wifiPassword ?? '', doorCode: g.doorCode ?? '' }
        : { ...empty, wifiPassword: '', doorCode: '' });
    }
  }, [guide.isSuccess, guide.data]);

  const save = useMutation({
    mutationFn: () => api<HostArrivalGuide>(`/host/properties/${id}/arrival-guide`, { method: 'PUT', body: form }),
    onSuccess: (g) => { qc.setQueryData(key, g); toast.success('Check-in guide saved'); },
    onError: (e) => toast.error((e as Error).message),
  });

  if (guide.isPending) return <PageLoader />;
  if (guide.isError) return <ErrorState error={guide.error} onRetry={() => guide.refetch()} />;

  const set = (k: keyof ArrivalGuideRequest) => (e: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) => setForm((f) => ({ ...f, [k]: e.target.value }));

  return (
    <div className="max-w-2xl">
      <PageHeader title="Check-in guide" subtitle="Guests see directions a week before arrival and the codes from the day before. Codes are stored encrypted." />
      {!guide.data && <p className="mb-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-800">No guide yet: guests currently only see your house rules and check-in time.</p>}
      <form className="card space-y-4 p-6" onSubmit={(e) => { e.preventDefault(); save.mutate(); }}>
        <div><label className="label" htmlFor="directions">Getting there</label><textarea id="directions" className="input min-h-24" maxLength={2000} value={form.directions ?? ''} onChange={set('directions')} placeholder="Nearest station, landmarks, which entrance…" /></div>
        <div><label className="label" htmlFor="access">Getting in</label><textarea id="access" className="input min-h-24" maxLength={2000} value={form.accessInstructions ?? ''} onChange={set('accessInstructions')} placeholder="Where the lockbox or keypad is, which floor…" /></div>
        <div><label className="label" htmlFor="parking">Parking</label><textarea id="parking" className="input min-h-16" maxLength={2000} value={form.parking ?? ''} onChange={set('parking')} /></div>
        <div className="grid gap-4 sm:grid-cols-2">
          <div><label className="label" htmlFor="door-code">Door or lockbox code</label><input id="door-code" className="input font-mono" maxLength={100} autoComplete="off" value={form.doorCode ?? ''} onChange={set('doorCode')} /></div>
          <div><label className="label" htmlFor="wifi-name">Wi-Fi name</label><input id="wifi-name" className="input" maxLength={100} value={form.wifiName ?? ''} onChange={set('wifiName')} /></div>
          <div><label className="label" htmlFor="wifi-password">Wi-Fi password</label><input id="wifi-password" className="input font-mono" maxLength={100} autoComplete="off" value={form.wifiPassword ?? ''} onChange={set('wifiPassword')} /></div>
        </div>
        <div className="flex items-center justify-between gap-3">
          <Link to="/host/properties" className="link text-sm">Back to listings</Link>
          <button className="btn-primary" disabled={save.isPending}>{save.isPending ? <Spinner /> : 'Save guide'}</button>
        </div>
      </form>
    </div>
  );
}

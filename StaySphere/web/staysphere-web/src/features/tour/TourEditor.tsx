import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDown, ArrowLeft, ArrowUp, Compass, DoorOpen, Rotate3d, Trash2, Upload } from 'lucide-react';
import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router';
import { api, ApiError } from '@/api/client';
import type { PropertyDetail, TourHotspot, TourScene } from '@/api/types';
import { EmptyState, ErrorState, PageHeader, Skeleton } from '@/components/ui';
import { toast } from '@/lib/toast';
import type { SceneEditorHandle } from './SceneEditorViewer';
import { TourButton } from './TourButton';

const SceneEditorViewer = lazy(() => import('./SceneEditorViewer'));
const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback);

function SceneEditor({ propertyId, scene, scenes }: { propertyId: string; scene: TourScene; scenes: TourScene[] }) {
  const qc = useQueryClient();
  const viewer = useRef<SceneEditorHandle>(null);
  const [name, setName] = useState(scene.name);
  const [initialYaw, setInitialYaw] = useState(scene.initialYaw);
  const [doors, setDoors] = useState<TourHotspot[]>(scene.hotspots);
  const [pending, setPending] = useState<{ yaw: number; pitch: number } | null>(null);
  const others = scenes.filter((s) => s.id !== scene.id);
  const [target, setTarget] = useState(others[0]?.id ?? '');
  useEffect(() => { setName(scene.name); setInitialYaw(scene.initialYaw); setDoors(scene.hotspots); setPending(null); }, [scene]);

  const save = useMutation({
    mutationFn: () => api<TourScene>(`/properties/${propertyId}/tour/scenes/${scene.id}`, { method: 'PUT', body: { name, initialYaw, hotspots: doors } }),
    onSuccess: () => { toast.success(`Saved ${name}`); void qc.invalidateQueries({ queryKey: ['property', propertyId] }); },
    onError: (e) => toast.error(errorText(e, 'Could not save the room')),
  });
  const roomName = (id: string) => scenes.find((s) => s.id === id)?.name ?? 'Unknown room';
  const markers = [...doors.map((d) => ({ yaw: d.yaw, pitch: d.pitch, label: roomName(d.targetSceneId) })),
    ...(pending ? [{ ...pending, label: 'New doorway', pending: true }] : [])];

  return (
    <div className="card space-y-4 p-5">
      <div className="flex flex-wrap items-end gap-3">
        <label className="block flex-1 text-sm font-medium">Room name<input className="input mt-1" maxLength={60} value={name} onChange={(e) => setName(e.target.value)} /></label>
        <button className="btn-secondary" onClick={() => { const y = viewer.current?.currentYaw() ?? 0; setInitialYaw(y); toast.info(`Guests will start facing ${y}°`); }}>
          <Compass className="h-4 w-4" /> Start view = current view
        </button>
      </div>
      <Suspense fallback={<Skeleton className="h-80" />}>
        <SceneEditorViewer ref={viewer} url={scene.url} doors={markers} onPick={(yaw, pitch) => setPending({ yaw, pitch })} />
      </Suspense>
      {others.length === 0 ? <p className="text-sm text-slate-500">Add another room to link doorways between rooms.</p> : (
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <DoorOpen className="h-4 w-4 text-slate-500" aria-hidden />
          {pending ? <span>Doorway at {pending.yaw}°, {pending.pitch}° leads to</span> : <span className="text-slate-500">Click a door in the room above to add a doorway.</span>}
          {pending && <>
            <select className="input !w-auto" aria-label="Doorway leads to" value={target} onChange={(e) => setTarget(e.target.value)}>
              {others.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
            <button className="btn-secondary !py-1.5 text-xs" onClick={() => { setDoors([...doors, { targetSceneId: target, ...pending }]); setPending(null); }}>Add doorway</button>
          </>}
        </div>
      )}
      {doors.length > 0 && (
        <ul className="flex flex-wrap gap-2 text-sm" aria-label="Doorways">
          {doors.map((d, i) => (
            <li key={i} className="flex items-center gap-1 rounded-full bg-slate-100 py-1 pr-1 pl-3">→ {roomName(d.targetSceneId)} <span className="text-xs text-slate-500">({d.yaw}°)</span>
              <button className="rounded-full p-1 hover:bg-slate-200" aria-label={`Remove doorway to ${roomName(d.targetSceneId)}`} onClick={() => setDoors(doors.filter((_, j) => j !== i))}><Trash2 className="h-3.5 w-3.5" /></button>
            </li>
          ))}
        </ul>
      )}
      <button className="btn-primary" disabled={save.isPending || !name.trim()} onClick={() => save.mutate()}>{save.isPending ? 'Saving…' : 'Save room'}</button>
    </div>
  );
}

/** Host: build the listing's 360° virtual tour. */
export function TourEditorPage() {
  const { id = '' } = useParams();
  const qc = useQueryClient();
  const property = useQuery({ queryKey: ['property', id], queryFn: () => api<PropertyDetail>(`/properties/${id}`) });
  const [selected, setSelected] = useState<string | null>(null);
  const [name, setName] = useState('');
  const fileInput = useRef<HTMLInputElement>(null);
  const refresh = () => qc.invalidateQueries({ queryKey: ['property', id] });

  const upload = useMutation({
    mutationFn: (file: File) => { const f = new FormData(); f.append('file', file); f.append('name', name.trim()); return api<TourScene>(`/properties/${id}/tour/scenes`, { method: 'POST', body: f }); },
    onSuccess: (s) => { toast.success(`Added ${s.name}`); setName(''); if (fileInput.current) fileInput.current.value = ''; setSelected(s.id); void refresh(); },
    onError: (e) => toast.error(errorText(e, 'Upload failed')),
  });
  const remove = useMutation({
    mutationFn: (sceneId: string) => api(`/properties/${id}/tour/scenes/${sceneId}`, { method: 'DELETE' }),
    onSuccess: () => { setSelected(null); void refresh(); },
    onError: (e) => toast.error(errorText(e, 'Could not delete the room')),
  });
  const reorder = useMutation({
    mutationFn: (sceneIds: string[]) => api(`/properties/${id}/tour/order`, { method: 'PUT', body: { sceneIds } }),
    onSuccess: () => void refresh(),
  });

  if (property.isLoading) return <Skeleton className="h-96" />;
  if (property.isError) return <ErrorState error={property.error} onRetry={() => property.refetch()} />;
  const p = property.data!;
  const scenes = [...(p.tour ?? [])].sort((a, b) => a.sortOrder - b.sortOrder);
  const active = scenes.find((s) => s.id === selected) ?? scenes[0];
  const move = (index: number, by: number) => {
    const ids = scenes.map((s) => s.id);
    [ids[index], ids[index + by]] = [ids[index + by], ids[index]];
    reorder.mutate(ids);
  };

  return (
    <section className="max-w-5xl">
      <Link to="/host/properties" className="mb-2 inline-flex items-center gap-1 text-sm text-slate-600 hover:underline"><ArrowLeft className="h-4 w-4" /> Listings</Link>
      <PageHeader title="360° virtual tour" subtitle={`${p.title}: one 360° photo per room, linked by doorways, so guests can walk through before they book.`}
        actions={<TourButton scenes={scenes} title={p.title} />} />

      <form className="card mb-6 flex flex-wrap items-end gap-3 p-5" onSubmit={(e) => { e.preventDefault(); const f = fileInput.current?.files?.[0]; if (f && name.trim()) upload.mutate(f); }}>
        <label className="block text-sm font-medium">Room name<input className="input mt-1" maxLength={60} placeholder="e.g. Living room" value={name} onChange={(e) => setName(e.target.value)} required /></label>
        <label className="block flex-1 text-sm font-medium">360° photo (equirectangular, 2:1, up to 30 MB)
          <input ref={fileInput} type="file" accept="image/jpeg,image/png,image/webp" className="input mt-1" required />
        </label>
        <button className="btn-primary" disabled={upload.isPending}><Upload className="h-4 w-4" /> {upload.isPending ? 'Uploading…' : 'Add room'}</button>
        <p className="w-full text-xs text-slate-500">Take it with a 360° camera (e.g. Insta360, Ricoh Theta) or a 360° photo app, standing in the middle of the room.</p>
      </form>

      {scenes.length === 0 ? <EmptyState icon={<Rotate3d className="h-7 w-7" />} title="No rooms yet" description="Add the first room above." /> : (
        <div className="grid gap-6 lg:grid-cols-[260px_1fr]">
          <ol className="space-y-2" aria-label="Rooms in tour order">
            {scenes.map((s, i) => (
              <li key={s.id} className={`flex items-center gap-2 rounded-xl border p-2 ${active?.id === s.id ? 'border-slate-900 bg-slate-50' : 'border-slate-200'}`}>
                <button className="flex flex-1 items-center gap-2 text-left text-sm" onClick={() => setSelected(s.id)} aria-current={active?.id === s.id ? 'true' : undefined}>
                  <img src={s.thumbnailUrl} alt="" className="h-10 w-20 rounded object-cover" /><span><span className="font-medium">{s.name}</span><br /><span className="text-xs text-slate-500">{s.hotspots.length} doorway{s.hotspots.length === 1 ? '' : 's'}</span></span>
                </button>
                <div className="flex flex-col">
                  <button className="rounded p-0.5 hover:bg-slate-100 disabled:opacity-30" disabled={i === 0} aria-label={`Move ${s.name} up`} onClick={() => move(i, -1)}><ArrowUp className="h-3.5 w-3.5" /></button>
                  <button className="rounded p-0.5 hover:bg-slate-100 disabled:opacity-30" disabled={i === scenes.length - 1} aria-label={`Move ${s.name} down`} onClick={() => move(i, 1)}><ArrowDown className="h-3.5 w-3.5" /></button>
                </div>
                <button className="rounded p-1 text-red-700 hover:bg-red-50" aria-label={`Delete ${s.name}`} onClick={() => confirm(`Delete ${s.name} from the tour?`) && remove.mutate(s.id)}><Trash2 className="h-4 w-4" /></button>
              </li>
            ))}
          </ol>
          {active && <SceneEditor key={active.id} propertyId={id} scene={active} scenes={scenes} />}
        </div>
      )}
    </section>
  );
}

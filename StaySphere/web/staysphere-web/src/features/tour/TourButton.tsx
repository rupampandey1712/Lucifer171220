import { Rotate3d, X } from 'lucide-react';
import { lazy, Suspense, useEffect, useState } from 'react';
import type { TourScene } from '@/api/types';
import { Skeleton } from '@/components/ui';

const TourViewer = lazy(() => import('./TourViewer'));

/** "Take the 360° tour" on a listing: opens the first-person walkthrough full screen. */
export function TourButton({ scenes, title }: { scenes: TourScene[]; title: string }) {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && setOpen(false);
    window.addEventListener('keydown', onKey);
    document.body.style.overflow = 'hidden';
    return () => { window.removeEventListener('keydown', onKey); document.body.style.overflow = ''; };
  }, [open]);
  if (scenes.length === 0) return null;

  return (
    <>
      <button className="btn-secondary" onClick={() => setOpen(true)}>
        <Rotate3d className="h-4 w-4" /> Take the 360° tour <span className="text-xs text-slate-500">({scenes.length} room{scenes.length === 1 ? '' : 's'})</span>
      </button>
      {open && (
        <div className="fixed inset-0 z-[1000] flex flex-col bg-black" role="dialog" aria-modal="true" aria-label={`360° tour of ${title}`}>
          <div className="flex items-center justify-between px-4 py-2 text-white">
            <p className="font-medium">{title}: 360° tour</p>
            <button className="rounded-full p-2 hover:bg-white/10" aria-label="Close tour" onClick={() => setOpen(false)}><X className="h-5 w-5" /></button>
          </div>
          <div className="min-h-0 flex-1">
            <Suspense fallback={<Skeleton className="h-full rounded-none bg-slate-800" />}><TourViewer scenes={scenes} title={title} /></Suspense>
          </div>
        </div>
      )}
    </>
  );
}

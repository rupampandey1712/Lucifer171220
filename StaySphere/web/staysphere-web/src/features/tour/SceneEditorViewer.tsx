import '@photo-sphere-viewer/core/index.css';
import '@photo-sphere-viewer/markers-plugin/index.css';
import { Viewer } from '@photo-sphere-viewer/core';
import { MarkersPlugin } from '@photo-sphere-viewer/markers-plugin';
import { forwardRef, useEffect, useImperativeHandle, useRef } from 'react';

const toDeg = (rad: number) => Math.round(((rad * 180) / Math.PI) * 10) / 10;
/** Viewer yaw is 0…2π; the API uses −180…180 (0 = centre of the photo). */
const yawDeg = (rad: number) => { const d = toDeg(rad); return d > 180 ? Math.round((d - 360) * 10) / 10 : d; };

export interface SceneEditorHandle { currentYaw(): number }
export interface EditorDoor { yaw: number; pitch: number; label: string; pending?: boolean }

/** One room in the editor: shows its doorways as markers and reports clicks (yaw/pitch in degrees) for placing new ones. */
const SceneEditorViewer = forwardRef<SceneEditorHandle, { url: string; doors: EditorDoor[]; onPick: (yaw: number, pitch: number) => void }>(
  function SceneEditorViewer({ url, doors, onPick }, ref) {
    const container = useRef<HTMLDivElement>(null);
    const viewer = useRef<Viewer | null>(null);
    const pick = useRef(onPick);
    pick.current = onPick;

    useImperativeHandle(ref, () => ({ currentYaw: () => (viewer.current ? yawDeg(viewer.current.getPosition().yaw) : 0) }), []);

    useEffect(() => {
      if (!container.current) return;
      const v = new Viewer({ container: container.current, panorama: url, navbar: ['zoom', 'move', 'fullscreen'], defaultZoomLvl: 20, plugins: [MarkersPlugin] });
      v.addEventListener('click', ({ data }) => { if (!data.rightclick) pick.current(yawDeg(data.yaw), toDeg(data.pitch)); });
      viewer.current = v;
      return () => { viewer.current = null; v.destroy(); };
    }, [url]);

    useEffect(() => {
      const v = viewer.current;
      if (!v) return;
      const markers = v.getPlugin<MarkersPlugin>(MarkersPlugin);
      const sync = () => markers.setMarkers(doors.map((d, i) => ({
        id: `door-${i}`,
        position: { yaw: `${d.yaw}deg`, pitch: `${d.pitch}deg` },
        html: `<span style="display:inline-block;padding:4px 10px;border-radius:999px;font:600 12px system-ui;color:#fff;background:${d.pending ? '#f97316' : '#0d9488'};box-shadow:0 1px 4px #0006">${d.pending ? '＋ ' : '→ '}${d.label.replace(/[<>&]/g, '')}</span>`,
        anchor: 'center center',
      })));
      if (v.state.ready) sync(); else v.addEventListener('ready', sync, { once: true });
    }, [doors]);

    return <div ref={container} className="h-80 w-full overflow-hidden rounded-xl bg-black sm:h-96" aria-label="Click in the room to place a doorway" />;
  },
);

export default SceneEditorViewer;

import '@photo-sphere-viewer/core/index.css';
import '@photo-sphere-viewer/markers-plugin/index.css';
import '@photo-sphere-viewer/virtual-tour-plugin/index.css';
import { Viewer } from '@photo-sphere-viewer/core';
import { GyroscopePlugin } from '@photo-sphere-viewer/gyroscope-plugin';
import { MarkersPlugin } from '@photo-sphere-viewer/markers-plugin';
import { VirtualTourPlugin } from '@photo-sphere-viewer/virtual-tour-plugin';
import { clsx } from 'clsx';
import { useEffect, useRef, useState } from 'react';
import type { TourScene } from '@/api/types';

const deg = (value: number) => `${value}deg`;

/**
 * First-person 360° walkthrough (Photo Sphere Viewer + virtual-tour plugin): drag or tilt your phone to look around,
 * tap a doorway arrow to walk into the next room, or jump straight to a room below. Loaded lazily: it pulls in three.js.
 */
export default function TourViewer({ scenes, title }: { scenes: TourScene[]; title: string }) {
  const container = useRef<HTMLDivElement>(null);
  const tour = useRef<VirtualTourPlugin | null>(null);
  const ordered = [...scenes].sort((a, b) => a.sortOrder - b.sortOrder);
  const [current, setCurrent] = useState(ordered[0]?.id);

  useEffect(() => {
    if (!container.current || ordered.length === 0) return;
    const byId = new Map(ordered.map((s) => [s.id, s]));
    const viewer = new Viewer({
      container: container.current,
      loadingTxt: 'Loading room…',
      defaultZoomLvl: 30,
      touchmoveTwoFingers: false,
      mousewheelCtrlKey: false,
      navbar: ['zoom', 'move', 'gyroscope', 'caption', 'fullscreen'],
      plugins: [
        MarkersPlugin,
        GyroscopePlugin,
        [VirtualTourPlugin, {
          positionMode: 'manual',
          renderMode: '3d',
          startNodeId: ordered[0].id,
          nodes: ordered.map((s) => ({
            id: s.id,
            panorama: s.url,
            name: s.name,
            caption: `${title} · ${s.name}`,
            thumbnail: s.thumbnailUrl,
            links: s.hotspots.filter((h) => byId.has(h.targetSceneId)).map((h) => ({
              nodeId: h.targetSceneId,
              position: { yaw: deg(h.yaw), pitch: deg(h.pitch) },
            })),
          })),
        }],
      ],
    });
    const plugin = viewer.getPlugin<VirtualTourPlugin>(VirtualTourPlugin);
    tour.current = plugin;
    // Each room opens facing the view its host chose.
    plugin.addEventListener('node-changed', ({ node }) => {
      setCurrent(node.id);
      const scene = byId.get(node.id);
      if (scene) viewer.rotate({ yaw: deg(scene.initialYaw), pitch: 0 });
    });
    return () => { tour.current = null; viewer.destroy(); };
    // The tour is built once per set of scenes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [scenes]);

  return (
    <div className="flex h-full flex-col">
      <div ref={container} className="min-h-0 flex-1 bg-black" role="application" aria-label={`360° virtual tour of ${title}. Drag to look around; use the arrows to move between rooms.`} />
      <nav className="flex gap-2 overflow-x-auto bg-slate-950 p-2" aria-label="Rooms">
        {ordered.map((s) => (
          <button key={s.id} aria-current={current === s.id ? 'true' : undefined}
            className={clsx('flex shrink-0 items-center gap-2 rounded-lg p-1 pr-3 text-sm text-white ring-1', current === s.id ? 'bg-white/20 ring-white' : 'ring-white/20 hover:bg-white/10')}
            onClick={() => void tour.current?.setCurrentNode(s.id)}>
            <img src={s.thumbnailUrl} alt="" className="h-9 w-16 rounded object-cover" />{s.name}
          </button>
        ))}
      </nav>
    </div>
  );
}

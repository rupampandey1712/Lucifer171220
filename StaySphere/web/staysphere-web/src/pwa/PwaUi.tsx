import { useQuery, useQueryClient } from '@tanstack/react-query';
import { BellOff, BellRing, CloudOff, Download, HardDrive, RefreshCw, Share, Smartphone, SquarePlus } from 'lucide-react';
import { useState } from 'react';
import { Badge, Modal } from '@/components/ui';
import { useAuthStore } from '@/lib/auth-store';
import { toast } from '@/lib/toast';
import { usePwa, isIos, promptInstall } from './pwa-store';
import { disablePush, enablePush, getPushConfig, pushStatus, type PushStatus } from './push';
import { applyUpdate } from './register';
import { clearSavedData } from './session';

/** Offline notice and "new version" prompt, shown above every page. */
export function ConnectionBanner() {
  const online = usePwa((s) => s.online);
  const updateReady = usePwa((s) => s.updateReady);
  const offlineSession = useAuthStore((s) => !!s.user && !s.accessToken);
  return (
    <div aria-live="polite">
      {!online && (
        <div role="status" className="flex items-center justify-center gap-2 bg-slate-900 px-4 py-2 text-center text-sm text-white">
          <CloudOff className="h-4 w-4 shrink-0" aria-hidden />
          <span>You're offline. Trips, messages and listings you've opened are still here; changes need a connection.</span>
        </div>
      )}
      {online && offlineSession && (
        <div role="status" className="bg-amber-50 px-4 py-2 text-center text-sm text-amber-900">Reconnecting to your account…</div>
      )}
      {updateReady && (
        <div role="status" className="flex flex-wrap items-center justify-center gap-3 bg-brand-50 px-4 py-2 text-sm text-brand-900">
          <span>A new version of StaySphere is ready.</span>
          <button type="button" className="btn-primary !px-3 !py-1 text-sm" onClick={applyUpdate}><RefreshCw className="h-4 w-4" aria-hidden /> Reload</button>
        </div>
      )}
    </div>
  );
}

/** Whether to offer installing: the browser has a prompt ready, or it's iPhone/iPad Safari outside the app. */
export function useCanInstall(): boolean {
  const prompt = usePwa((s) => s.installPrompt);
  const installed = usePwa((s) => s.installed);
  return !installed && (!!prompt || isIos());
}

/** Starts installing: the browser's own dialog, or Add to Home Screen steps on iPhone/iPad. */
export function useInstall() {
  const [iosHelp, setIosHelp] = useState(false);
  const install = async () => {
    if (usePwa.getState().installPrompt) {
      if (await promptInstall()) toast.success('StaySphere is on your home screen');
    } else {
      setIosHelp(true);
    }
  };
  const help = <IosInstallHelp open={iosHelp} onClose={() => setIosHelp(false)} />;
  return { install, help };
}

function IosInstallHelp({ open, onClose }: { open: boolean; onClose: () => void }) {
  return (
    <Modal open={open} onClose={onClose} title="Add StaySphere to your Home Screen">
      <ol className="space-y-3 text-sm">
        <li className="flex gap-3"><Share className="h-5 w-5 shrink-0 text-brand-700" aria-hidden /> <span>In Safari, tap <strong>Share</strong> in the toolbar.</span></li>
        <li className="flex gap-3"><SquarePlus className="h-5 w-5 shrink-0 text-brand-700" aria-hidden /> <span>Choose <strong>Add to Home Screen</strong>, then <strong>Add</strong>.</span></li>
        <li className="flex gap-3"><Smartphone className="h-5 w-5 shrink-0 text-brand-700" aria-hidden /> <span>Open StaySphere from your Home Screen. You can then turn on notifications in Account.</span></li>
      </ol>
      <button type="button" className="btn-primary mt-5 w-full" onClick={onClose}>Got it</button>
    </Modal>
  );
}

const PUSH_TEXT: Record<PushStatus, string> = {
  on: 'On for this device. You’ll hear about messages, bookings and trip updates while StaySphere is closed.',
  off: 'Get messages, booking updates and trip reminders on this device, even when StaySphere is closed.',
  blocked: 'Notifications are blocked for StaySphere in this browser. Allow them in the site settings, then come back.',
  unavailable: 'Push notifications aren’t available right now.',
  unsupported: 'This browser doesn’t support push notifications.',
  'needs-install': 'On iPhone and iPad, add StaySphere to your Home Screen first, then turn notifications on from the app.',
};

/** Account → "This device": install, push notifications, data saved for offline use. */
export function DeviceSettings() {
  const qc = useQueryClient();
  const canInstall = useCanInstall();
  const installed = usePwa((s) => s.installed);
  const { install, help } = useInstall();
  const config = useQuery({ queryKey: ['push', 'config'], queryFn: getPushConfig, staleTime: 10 * 60_000, retry: false });
  const status = useQuery({
    queryKey: ['push', 'status', config.data?.enabled],
    queryFn: () => pushStatus(config.data, isIos() && !installed),
    enabled: !config.isLoading,
  });
  const [busy, setBusy] = useState(false);

  const toggle = async () => {
    setBusy(true);
    try {
      if (status.data === 'on') {
        await disablePush();
        toast.success('Notifications are off on this device');
      } else if (config.data) {
        await enablePush(config.data);
        toast.success('Notifications are on');
      }
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      setBusy(false);
      void qc.invalidateQueries({ queryKey: ['push', 'status'] });
    }
  };

  const clear = async () => {
    await clearSavedData();
    toast.success('Saved data removed from this device');
  };

  const s = status.data;
  return (
    <section className="card mb-6 p-6" aria-labelledby="device-heading">
      <h2 id="device-heading" className="mb-4 text-lg font-semibold">This device</h2>
      <div className="divide-y divide-slate-100">
        <div className="flex flex-wrap items-center justify-between gap-3 pb-4">
          <div className="max-w-md">
            <p className="font-medium">StaySphere app</p>
            <p className="text-sm text-slate-500">{installed ? 'Installed. It opens in its own window and works offline.'
              : 'Install StaySphere for a full-screen app that opens instantly and keeps your trips available offline.'}</p>
          </div>
          {installed ? <Badge tone="green">Installed</Badge>
            : canInstall ? <button type="button" className="btn-secondary" onClick={install}><Download className="h-4 w-4" aria-hidden /> Install app</button>
            : <span className="text-sm text-slate-500">Use your browser’s menu to install</span>}
        </div>
        <div className="flex flex-wrap items-center justify-between gap-3 py-4">
          <div className="max-w-md">
            <p className="font-medium">Push notifications</p>
            <p className="text-sm text-slate-500" id="push-help">{s ? PUSH_TEXT[s] : 'Checking…'}</p>
          </div>
          {(s === 'on' || s === 'off') && (
            <button type="button" aria-describedby="push-help" disabled={busy} onClick={toggle} className={s === 'on' ? 'btn-secondary' : 'btn-primary'}>
              {s === 'on' ? <><BellOff className="h-4 w-4" aria-hidden /> Turn off notifications</> : <><BellRing className="h-4 w-4" aria-hidden /> Turn on notifications</>}
            </button>
          )}
          {s === 'needs-install' && canInstall && <button type="button" className="btn-secondary" onClick={install}><Download className="h-4 w-4" aria-hidden /> How to install</button>}
        </div>
        <div className="flex flex-wrap items-center justify-between gap-3 pt-4">
          <div className="max-w-md">
            <p className="font-medium">Saved for offline</p>
            <p className="text-sm text-slate-500">Trips, messages and listings you open are kept on this device so you can see them without a connection.
              Door codes are never saved. Everything is removed when you log out.</p>
          </div>
          <button type="button" className="btn-ghost" onClick={clear}><HardDrive className="h-4 w-4" aria-hidden /> Remove saved data</button>
        </div>
      </div>
      {help}
    </section>
  );
}

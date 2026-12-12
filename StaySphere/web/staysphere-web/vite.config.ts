/// <reference types="vitest/config" />
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import { precacheList } from './src/pwa/sw-routes';

const apiTarget = process.env.VITE_API_PROXY ?? 'http://localhost:8081';

/** Files in public/ the app shell needs offline. */
const PUBLIC_SHELL = ['/favicon.svg', '/manifest.webmanifest', '/icons/icon-192.png', '/icons/badge-96.png'];

/**
 * Builds src/pwa/sw.ts into /sw.js (a stable URL, so browsers can find updates) and writes the build version and the
 * precache list into it. Production builds only; the dev server runs without a service worker.
 */
function serviceWorker(): Plugin {
  return {
    name: 'staysphere-pwa',
    apply: 'build',
    enforce: 'post',
    buildStart() {
      this.emitFile({ type: 'chunk', id: fileURLToPath(new URL('./src/pwa/sw.ts', import.meta.url)), fileName: 'sw.js' });
    },
    generateBundle(_, bundle) {
      const sw = bundle['sw.js'];
      if (!sw || sw.type !== 'chunk') return this.error('sw.js was not built');
      if (/^\s*(import|export)\b/m.test(sw.code)) return this.error('sw.js must be self-contained: the app must not import from src/pwa/sw-routes.ts');
      const files = Object.values(bundle)
        .filter((f) => f.fileName !== 'sw.js')
        .map((f) => ({
          fileName: f.fileName,
          size: f.type === 'chunk' ? Buffer.byteLength(f.code) : typeof f.source === 'string' ? Buffer.byteLength(f.source) : f.source.length,
          isEntry: f.type === 'chunk' && f.isEntry,
        }));
      const precache = [...precacheList(files), ...PUBLIC_SHELL];
      const version = createHash('sha256').update(files.map((f) => f.fileName).sort().join('\n')).digest('hex').slice(0, 12);
      sw.code = sw.code.replaceAll('__SW_VERSION__', JSON.stringify(version)).replaceAll('__SW_PRECACHE__', JSON.stringify(precache));
    },
  };
}

export default defineConfig({
  plugins: [react(), tailwindcss(), serviceWorker()],
  resolve: { alias: { '@': new URL('./src', import.meta.url).pathname } },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/hubs': { target: apiTarget, changeOrigin: true, ws: true },
      '/media': { target: apiTarget, changeOrigin: true },
    },
  },
  build: {
    sourcemap: true,
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (id.includes('node_modules/recharts') || id.includes('node_modules/d3-')) return 'charts';
          if (id.includes('node_modules/leaflet') || id.includes('node_modules/react-leaflet')) return 'maps';
          if (id.includes('node_modules/@microsoft/signalr')) return 'realtime';
          return undefined;
        },
      },
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    css: false,
  },
});

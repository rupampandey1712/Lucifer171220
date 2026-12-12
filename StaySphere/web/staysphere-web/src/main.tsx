import { QueryCache, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { StrictMode, useEffect } from 'react';
import { createRoot } from 'react-dom/client';
import { RouterProvider } from 'react-router';
import { ApiError, refreshSessionOutcome } from '@/api/client';
import { router } from '@/app/router';
import { PageLoader } from '@/components/ui';
import { useAuthStore } from '@/lib/auth-store';
import { toast } from '@/lib/toast';
import { syncPush } from '@/pwa/push';
import { startPwa } from '@/pwa/register';
import { savedUser, watchSession } from '@/pwa/session';
import './index.css';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 30_000,
      refetchOnWindowFocus: false,
      // Retry only transient failures; never 4xx.
      retry: (count, error) => count < 2 && (!(error instanceof ApiError) || error.status === 0 || error.status >= 500),
    },
  },
  queryCache: new QueryCache({ onError: (error, query) => { if (error instanceof ApiError && error.status === 429 && query.state.data !== undefined) toast.error(error.message); } }),
});

function App() {
  const initialized = useAuthStore((s) => s.initialized);
  useEffect(() => {
    const stopWatching = watchSession();
    // Restore the session from the HttpOnly refresh cookie (the access token is never persisted). Without a connection,
    // open as the person last signed in here so their saved trips and messages are readable; sign in properly once online.
    refreshSessionOutcome().then((outcome) => {
      if (outcome === 'ok') void syncPush();
      if (outcome === 'unreachable') {
        const user = savedUser();
        if (user) useAuthStore.getState().setUser(user);
      }
    }).finally(() => useAuthStore.getState().markInitialized());
    const reconnect = () => {
      const { user, accessToken } = useAuthStore.getState();
      if (user && !accessToken) void refreshSessionOutcome().then((outcome) => { if (outcome === 'ok') void queryClient.invalidateQueries(); });
    };
    window.addEventListener('online', reconnect);
    return () => {
      stopWatching();
      window.removeEventListener('online', reconnect);
    };
  }, []);
  if (!initialized) return <PageLoader />;
  return <RouterProvider router={router} />;
}

startPwa();

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>,
);

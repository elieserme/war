import { ReactNode, useState } from 'react';
import { MutationCache, QueryCache, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { toast } from 'sonner';
import { ApiError, errorMessage } from '@/api/client';

/** How long a query stays fresh (06 §10): lists 30 s, auxiliary registers 5 min, enums forever. */
export const STALE = { list: 30_000, register: 5 * 60_000, forever: Infinity } as const;

export function makeQueryClient() {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: STALE.list,
        // A 4xx does not get better by trying again (a 401 already went through the refresh)
        retry: (count, error) => !(error instanceof ApiError && error.status < 500) && count < 2,
        refetchOnWindowFocus: false,
      },
    },
    queryCache: new QueryCache({
      // A query that already had data and failed in the background: a toast, the data stays
      onError: (error, query) => {
        if (query.state.data !== undefined) toast.error(errorMessage(error));
      },
    }),
    mutationCache: new MutationCache({
      // A mutation with its own onError shows its error; the others get a toast
      onError: (error, _variables, _context, mutation) => {
        if (!mutation.options.onError) toast.error(errorMessage(error));
      },
    }),
  });
}

export function QueryProvider({ children }: { children: ReactNode }) {
  const [client] = useState(makeQueryClient);
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

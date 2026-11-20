/**
 * The queue of photos of the service orders (07 §10.5) for the screens: what is waiting (all of
 * the company, and by order), enqueue a photo, and a send when the connection comes back, when the
 * app opens and after each photo. Signing out empties it.
 */
import React, {useCallback, useContext, useEffect, useMemo, useState} from 'react';
import NetInfo from '@react-native-community/netinfo';
import {useQueryClient} from '@tanstack/react-query';

import {onSession} from '../auth/session';
import {clearQueue, enqueuePhoto, flushQueue, readQueue, type QueuedPhoto} from '../lib/photoQueue';
import {useAuth} from './useAuth';

interface PhotoQueueValue {
  waiting: QueuedPhoto[];
  add: (orderId: string, uri: string, width?: number, height?: number) => Promise<void>;
  flush: () => Promise<void>;
  sending: boolean;
}

const PhotoQueueContext = React.createContext<PhotoQueueValue | null>(null);

export function PhotoQueueProvider({children}: {children: React.ReactNode}) {
  const {company} = useAuth();
  const companyId = company?.id;
  const queryClient = useQueryClient();
  const [all, setAll] = useState<QueuedPhoto[]>([]);
  const [sending, setSending] = useState(false);

  const reload = useCallback(async () => setAll(await readQueue()), []);

  const flush = useCallback(async () => {
    if (!companyId) return;
    setSending(true);
    try {
      const before = (await readQueue()).length;
      await flushQueue(companyId);
      const after = await readQueue();
      setAll(after);
      if (after.length < before) queryClient.invalidateQueries({queryKey: ['service-orders', 'one']});
    } finally {
      setSending(false);
    }
  }, [companyId, queryClient]);

  const add = useCallback(
    async (orderId: string, uri: string, width?: number, height?: number) => {
      if (!companyId) return;
      await enqueuePhoto(companyId, orderId, uri, width, height);
      await reload();
      flush().catch(() => undefined);
    },
    [companyId, reload, flush],
  );

  // At the start (NetInfo calls the listener with the state of now) and each time the connection comes back
  useEffect(() => {
    let alive = true;
    readQueue().then((queue) => alive && setAll(queue));
    const stop = NetInfo.addEventListener((state) => {
      if (state.isConnected && state.isInternetReachable !== false) flush().catch(() => undefined);
    });
    return () => {
      alive = false;
      stop();
    };
  }, [flush]);

  useEffect(
    () =>
      onSession((event) => {
        if (event.type === 'signout' && event.reason === 'signout') {
          setAll([]);
          clearQueue().catch(() => undefined);
        }
      }),
    [],
  );

  const waiting = useMemo(() => all.filter((photo) => photo.companyId === companyId), [all, companyId]);
  const value = useMemo(() => ({waiting, add, flush, sending}), [waiting, add, flush, sending]);
  return <PhotoQueueContext.Provider value={value}>{children}</PhotoQueueContext.Provider>;
}

export function usePhotoQueue(): PhotoQueueValue {
  const value = useContext(PhotoQueueContext);
  if (!value) throw new Error('usePhotoQueue outside PhotoQueueProvider');
  return value;
}

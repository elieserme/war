/**
 * The queue of photos of the service orders (07 §10.5) for the screens: what waits (all, and by
 * order), enqueue a photo, and a send now. The queue is the outbox of the local database (13
 * §4.3): the sync sends it, in order, when there is connection.
 */
import React, {useCallback, useContext, useEffect, useMemo, useState} from 'react';

import {legacyPhotos, photoItem, photoOf, preparePhoto, type QueuedPhoto} from '../lib/photoQueue';
import {useAuth} from './useAuth';
import {useSync} from '../sync/context';

interface PhotoQueueValue {
  waiting: QueuedPhoto[];
  add: (orderId: string, uri: string, width?: number, height?: number) => Promise<void>;
  flush: () => Promise<void>;
  sending: boolean;
}

const PhotoQueueContext = React.createContext<PhotoQueueValue | null>(null);

export function PhotoQueueProvider({children}: {children: React.ReactNode}) {
  const {company} = useAuth();
  const {engine, state, wake} = useSync();
  const companyId = company?.id;
  const [waiting, setWaiting] = useState<QueuedPhoto[]>([]);

  const reload = useCallback(async () => {
    if (!engine) return;
    const items = await engine.items(0);
    setWaiting(items.map(photoOf).filter((photo): photo is QueuedPhoto => photo !== null));
  }, [engine]);

  // The old queue (before the local database) goes to the outbox once
  useEffect(() => {
    if (!engine || !companyId) return;
    let alive = true;
    (async () => {
      for (const photo of await legacyPhotos(companyId)) await engine.enqueue(photoItem(photo.orderId, photo.id, photo.uri));
      if (alive) {
        await reload();
        wake();
      }
    })().catch(() => undefined);
    return () => {
      alive = false;
    };
  }, [engine, companyId, reload, wake]);

  // Each sync may have sent some
  useEffect(() => {
    if (!engine) return;
    let alive = true;
    engine
      .items(0)
      .then((items) => alive && setWaiting(items.map(photoOf).filter((photo): photo is QueuedPhoto => photo !== null)))
      .catch(() => undefined);
    return () => {
      alive = false;
    };
  }, [engine, state?.pending, state?.conflicts, state?.syncedAt]);

  const add = useCallback(
    async (orderId: string, uri: string, width?: number, height?: number) => {
      if (!engine) throw new Error('local database not open');
      const photo = await preparePhoto(uri, width, height);
      await engine.enqueue(photoItem(orderId, photo.id, photo.uri));
      await reload();
      wake();
    },
    [engine, reload, wake],
  );

  const flush = useCallback(async () => wake(), [wake]);
  const value = useMemo(
    () => ({waiting: engine ? waiting : [], add, flush, sending: state?.status === 'syncing'}),
    [engine, waiting, add, flush, state?.status],
  );
  return <PhotoQueueContext.Provider value={value}>{children}</PhotoQueueContext.Provider>;
}

export function usePhotoQueue(): PhotoQueueValue {
  const value = useContext(PhotoQueueContext);
  if (!value) throw new Error('usePhotoQueue outside PhotoQueueProvider');
  return value;
}

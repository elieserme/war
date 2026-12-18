/**
 * The local database and its sync while signed in (13 §5): one database per user and company,
 * opened when the session starts and closed when it ends; the service keeps it in step with the
 * API (sync/service.ts). The screens read the database (F13.3) and wake the service after a
 * write. Signing out erases the database (asking first when something did not arrive); a device
 * disconnected by its user or an admin erases it too and signs out (13 §4.4).
 */
import {hasUnsent} from '../sync/signed';
import React, {useCallback, useEffect, useMemo, useRef, useState} from 'react';
import {useQueryClient} from '@tanstack/react-query';
import {Alert, AppState, Platform} from 'react-native';
import NetInfo from '@react-native-community/netinfo';
import Constants from 'expo-constants';
import {fetch as streamFetch} from 'expo/fetch';

import {API_URL} from '../config';
import {getAccessToken, onSession, refreshSession} from '../auth/session';
import {deleteLocalDb, openLocalDb} from '../db/expo';
import {clearPhotoQueueDir, deletePhotoFile} from '../lib/photoQueue';
import {SyncEngine} from '../sync/engine';
import type {StreamFetch} from '../sync/events';
import {apiHttp} from '../sync/http';
import {SyncService} from '../sync/service';
import {setActiveSync} from '../sync/background';
import {pushToken} from '../sync/push';
import {registerSync, unregisterSync} from '../sync/task';
import {useAuth} from './useAuth';
import {useTranslation} from './useTranslation';
import {LOCAL, OfflineContext, SyncContext, type SyncContextValue, type SyncHandles, SyncHandlesContext, useSyncHandles} from '../sync/context';

export {LOCAL, useLocalDb, useSync, useSyncHandles} from '../sync/context';

const closed: SyncContextValue = {db: null, engine: null, state: null, wake: () => {}, erase: async () => {}};

interface Open {
  close: () => Promise<void>;
  companyId: string;
  userId: string;
}

export function SyncProvider({children}: {children: React.ReactNode}) {
  const {status, user, company, signOut} = useAuth();
  const [value, setValue] = useState<SyncContextValue>(closed);
  const userId = status === 'signedIn' ? user?.id : undefined;
  const companyId = status === 'signedIn' ? company?.id : undefined;
  // signOut changes with every state of the session; the database must not
  const signOutRef = useRef(signOut);
  useEffect(() => {
    signOutRef.current = signOut;
  }, [signOut]);
  const open = useRef<Open | null>(null);
  const visited = useRef<Map<string, {companyId: string; userId: string}>>(new Map());

  /** Closes the database of the session and erases every company DB opened on this session + queued photos */
  const erase = useCallback(async () => {
    const current = open.current;
    open.current = null;
    setValue(closed);
    await setActiveSync(null);
    await unregisterSync();
    if (current) {
      visited.current.set(`${current.companyId}:${current.userId}`, {
        companyId: current.companyId,
        userId: current.userId,
      });
      await current.close();
    }
    const toDelete = Array.from(visited.current.values());
    visited.current.clear();
    for (const pair of toDelete) {
      await deleteLocalDb(pair.companyId, pair.userId).catch(() => undefined);
    }
    await clearPhotoQueueDir();
  }, []);

  // Ensure background sync stops on any session end (including expiration / forgetLocked), not only explicit signOut
  useEffect(
    () =>
      onSession((event) => {
        if (event.type === 'signout') {
          void setActiveSync(null).catch(() => undefined);
          void unregisterSync().catch(() => undefined);
        }
      }),
    [],
  );

  useEffect(() => {
    if (!userId || !companyId) return;
    let ended = false;
    (async () => {
      const local = await openLocalDb(companyId, userId);
      if (ended) {
        await local.close();
        return;
      }
      const engine = new SyncEngine({
        db: local.db,
        http: apiHttp,
        platform: Platform.OS === 'ios' ? 'ios' : 'android',
        deviceName: Constants.deviceName ?? null,
        appVersion: Constants.expoConfig?.version ?? null,
        // The file of a photo that went up or was discarded
        onDone: deletePhotoFile,
        pushToken,
      });
      const deviceId = await engine.deviceId();
      const service = new SyncService({
        engine,
        events: {
          url: `${API_URL}/sync/events?deviceId=${deviceId}`,
          fetch: streamFetch as unknown as StreamFetch,
          token: getAccessToken,
          refresh: async () => {
            try {
              return (await refreshSession(getAccessToken())) !== null;
            } catch {
              return true;
            }
          },
        },
        onNetwork: (listener) => NetInfo.addEventListener((s) => listener(!!s.isConnected)),
        onAppState: (listener) => {
          const subscription = AppState.addEventListener('change', (next) => listener(next === 'active'));
          return () => subscription.remove();
        },
        onEnd: (outcome) => {
          if (outcome !== 'revoked') return;
          // Disconnected: what the device keeps is erased (13 §4.4)
          void erase()
            .catch(() => undefined)
            .then(() => signOutRef.current());
        },
      });
      const off = service.subscribe((state) => setValue((v) => (v.engine === engine ? {...v, state} : v)));
      let closing: Promise<void> | null = null;
      visited.current.set(`${companyId}:${userId}`, {companyId, userId});
      open.current = {
        companyId,
        userId,
        close: () =>
          (closing ??= (async () => {
            off();
            service.stop();
            await local.close().catch(() => undefined);
          })()),
      };
      setValue({db: local.db, engine, state: service.state, wake: () => service.wake(), erase});
      service.start();
      // The background task syncs this session while the app is not open (13 §7)
      await setActiveSync({companyId, userId});
      await registerSync();
    })().catch(() => {
      // The database could not be opened (a key lost with a restored backup): the app goes on
      // online, as before the local database
    });
    return () => {
      ended = true;
      const current = open.current;
      open.current = null;
      void current?.close();
      setValue(closed);
    };
  }, [userId, companyId, erase]);

  // A sync that changed the local data reads again what the screens read from the database. Not
  // every sync: one that brought and sent nothing (most of them, every 30 s) leaves the data as
  // it was, and reading every list again would cost battery for nothing
  const queryClient = useQueryClient();
  const seen = useRef<string | null>(null);
  const dataVersion = value.state?.syncedAt ? value.state.dataVersion : null;
  useEffect(() => {
    if (dataVersion !== null && dataVersion !== seen.current) {
      seen.current = dataVersion;
      void queryClient.invalidateQueries({predicate: (query) => query.queryKey.includes(LOCAL)});
    }
  }, [dataVersion, queryClient]);

  const {db, engine, wake, erase: eraseNow} = value;
  const ready = !!value.state?.syncedAt;
  const deviceNumber = value.state?.deviceNumber ?? null;
  const handles = useMemo<SyncHandles>(
    () => ({db, engine, ready, deviceNumber, wake, erase: eraseNow}),
    [db, engine, ready, deviceNumber, wake, eraseNow],
  );
  return (
    <SyncContext.Provider value={value}>
      <SyncHandlesContext.Provider value={handles}>
        <OfflineContext.Provider value={value.state?.status === 'offline'}>{children}</OfflineContext.Provider>
      </SyncHandlesContext.Provider>
    </SyncContext.Provider>
  );
}

/**
 * Signing out of this device (13 §4.4): with items that did not arrive, it asks to wait for the
 * connection; "Sair mesmo assim" asks again and drops them. Then the database is erased and the
 * session ends.
 */
export function useSignOut(): (allDevices?: boolean) => Promise<void> {
  const {db, engine, erase} = useSyncHandles();
  const {signOut} = useAuth();
  const {t} = useTranslation();
  return useCallback(
    async (allDevices = false) => {
      const go = async (anyway = false) => {
        if (db && await hasUnsent(db)) {
          Alert.alert('NFC-e pendente', 'Sincronize as vendas e resolva os conflitos fiscais antes de apagar a base local.');
          return;
        }
        // The NFC-e printed off-line of the sales dropped: their numbers go to be inutilized
        if (anyway && engine) await engine.releaseNumbers().catch(() => undefined);
        await erase().catch(() => undefined);
        await signOut(allDevices);
      };
      const counts = engine ? await engine.counts().catch(() => ({pending: 0, conflicts: 0})) : {pending: 0, conflicts: 0};
      const count = counts.pending + counts.conflicts;
      if (!count) return go();
      Alert.alert(t('sync.signOutTitle'), t('sync.signOutText', {count}), [
        {text: t('sync.signOutWait'), style: 'cancel'},
        {
          text: t('sync.signOutAnyway'),
          style: 'destructive',
          onPress: () =>
            Alert.alert(t('sync.signOutSureTitle'), t('sync.signOutSureText'), [
              {text: t('common.cancel'), style: 'cancel'},
              {text: t('sync.signOutDiscard'), style: 'destructive', onPress: () => void go(true)},
            ]),
        },
      ]);
    },
    [db, engine, erase, signOut, t],
  );
}

/**
 * What a sale or an order made without connection needs (13 §4.1): the permission, the local
 * database loaded and the device's number for the provisional code; null when it cannot be.
 */
export function useOfflineWriter(permission: 'sales.offline' | 'service_orders.offline') {
  const {db, engine, ready: loaded, deviceNumber, wake} = useSyncHandles();
  const {can, user} = useAuth();
  const ready = !!db && !!engine && loaded && deviceNumber !== null && !!user && can(permission);
  return ready ? {db: db!, engine: engine!, deviceNumber: deviceNumber!, userId: user!.id, wake} : null;
}

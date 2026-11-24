/**
 * The local database and its sync while signed in (13 §5): one database per user and company,
 * opened when the session starts and closed when it ends; the service keeps it in step with the
 * API (sync/service.ts). The screens read the database (F13.3) and wake the service after a
 * write. A device disconnected by its user or an admin erases its database and signs out.
 */
import React, {createContext, useContext, useEffect, useMemo, useState} from 'react';
import {AppState, Platform} from 'react-native';
import NetInfo from '@react-native-community/netinfo';
import Constants from 'expo-constants';
import {fetch as streamFetch} from 'expo/fetch';

import {API_URL} from '../config';
import {getAccessToken, refreshSession} from '../auth/session';
import {deleteLocalDb, openLocalDb} from '../db/expo';
import type {Db} from '../db/types';
import {SyncEngine} from '../sync/engine';
import type {StreamFetch} from '../sync/events';
import {apiHttp} from '../sync/http';
import {SyncService, type SyncState} from '../sync/service';
import {useAuth} from './useAuth';

export interface SyncContextValue {
  /** The database of the session; null while it opens and when signed out */
  db: Db | null;
  engine: SyncEngine | null;
  state: SyncState | null;
  /** A sync now (after a screen wrote something) */
  wake: () => void;
}

const SyncContext = createContext<SyncContextValue>({db: null, engine: null, state: null, wake: () => {}});

export function SyncProvider({children}: {children: React.ReactNode}) {
  const {status, user, company, signOut} = useAuth();
  const [value, setValue] = useState<SyncContextValue>({db: null, engine: null, state: null, wake: () => {}});
  const userId = status === 'signedIn' ? user?.id : undefined;
  const companyId = status === 'signedIn' ? company?.id : undefined;

  useEffect(() => {
    if (!userId || !companyId) return;
    let closed = false;
    let cleanup = () => {};
    (async () => {
      const local = await openLocalDb(companyId, userId);
      if (closed) {
        await local.close();
        return;
      }
      const engine = new SyncEngine({
        db: local.db,
        http: apiHttp,
        platform: Platform.OS === 'ios' ? 'ios' : 'android',
        deviceName: Constants.deviceName ?? null,
        appVersion: Constants.expoConfig?.version ?? null,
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
          void (async () => {
            await local.close();
            await deleteLocalDb(companyId, userId);
            await signOut();
          })();
        },
      });
      const off = service.subscribe((state) => setValue((v) => ({...v, state})));
      setValue({db: local.db, engine, state: service.state, wake: () => service.wake()});
      service.start();
      cleanup = () => {
        off();
        service.stop();
        void local.close().catch(() => undefined);
      };
    })().catch(() => {
      // The database could not be opened (a key lost with a restored backup): the app goes on
      // online, as before the local database
    });
    return () => {
      closed = true;
      cleanup();
      setValue({db: null, engine: null, state: null, wake: () => {}});
    };
  }, [userId, companyId, signOut]);

  const memo = useMemo(() => value, [value]);
  return <SyncContext.Provider value={memo}>{children}</SyncContext.Provider>;
}

export function useSync(): SyncContextValue {
  return useContext(SyncContext);
}

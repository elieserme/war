/**
 * The background task of the sync (13 §7), defined when the bundle loads (index.js), as
 * expo-task-manager wants: the system may start the app's JS only to run it. registerSync and
 * unregisterSync turn it on while signed in and off when signing out.
 */
import NetInfo from '@react-native-community/netinfo';
import * as BackgroundTask from 'expo-background-task';
import Constants from 'expo-constants';
import * as TaskManager from 'expo-task-manager';
import {Platform} from 'react-native';

import {getRefreshToken, loadStoredSession} from '../auth/session';
import {openLocalDb} from '../db/expo';
import {deletePhotoFile} from '../lib/photoQueue';
import {backgroundSync, getActiveSync, TASK} from './background';
import {SyncEngine} from './engine';
import {apiHttp} from './http';

TaskManager.defineTask(TASK, async () => {
  try {
    const outcome = await backgroundSync({
      active: getActiveSync,
      // The session of the app when it is alive, else the kept refresh token
      session: async () => !!getRefreshToken() || (await loadStoredSession()),
      open: async ({companyId, userId}) => {
        const local = await openLocalDb(companyId, userId);
        const engine = new SyncEngine({
          db: local.db,
          http: apiHttp,
          platform: Platform.OS === 'ios' ? 'ios' : 'android',
          deviceName: Constants.deviceName ?? null,
          appVersion: Constants.expoConfig?.version ?? null,
          owner: 'task',
          onDone: deletePhotoFile,
        });
        return {db: local.db, engine, close: local.close};
      },
      unmetered: async () => {
        const state = await NetInfo.fetch();
        return state.type === 'wifi' || state.details?.isConnectionExpensive === false;
      },
    });
    return outcome === 'timeout' ? BackgroundTask.BackgroundTaskResult.Failed : BackgroundTask.BackgroundTaskResult.Success;
  } catch {
    return BackgroundTask.BackgroundTaskResult.Failed;
  }
});

/** On while signed in: the system runs it about every 15 min at best */
export async function registerSync(): Promise<void> {
  try {
    const status = await BackgroundTask.getStatusAsync();
    if (status !== BackgroundTask.BackgroundTaskStatus.Available) return;
    if (!(await TaskManager.isTaskRegisteredAsync(TASK))) await BackgroundTask.registerTaskAsync(TASK, {minimumInterval: 15});
  } catch {
    // Not available (Expo Go, a simulator): the app syncs while open
  }
}

export async function unregisterSync(): Promise<void> {
  try {
    if (await TaskManager.isTaskRegisteredAsync(TASK)) await BackgroundTask.unregisterTaskAsync(TASK);
  } catch {
    // Not registered
  }
}

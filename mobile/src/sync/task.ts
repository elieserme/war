/**
 * The background task of the sync (13 §7), defined when the bundle loads (index.js), as
 * expo-task-manager wants: the system may start the app's JS only to run it. The silent push
 * (13 §3.4) wakes the same run through expo-notifications. registerSync and unregisterSync turn
 * both on while signed in and off when signing out.
 */
import NetInfo from '@react-native-community/netinfo';
import * as BackgroundTask from 'expo-background-task';
import Constants from 'expo-constants';
import * as Notifications from 'expo-notifications';
import * as TaskManager from 'expo-task-manager';
import {Platform} from 'react-native';

import {getRefreshToken, loadStoredSession} from '../auth/session';
import {openLocalDb} from '../db/expo';
import {deletePhotoFile} from '../lib/photoQueue';
import {backgroundSync, getActiveSync, TASK} from './background';
import {SyncEngine} from './engine';
import {apiHttp} from './http';
import {pushToken} from './push';

/** The task the silent push wakes (13 §3.4) */
const PUSH_TASK = 'decisao-push';

/** One run of the sync in the background, for the task of the system and for the push */
async function runInBackground(): Promise<'ok' | 'failed'> {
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
          pushToken,
        });
        return {db: local.db, engine, close: local.close};
      },
      unmetered: async () => {
        const state = await NetInfo.fetch();
        return state.type === 'wifi' || state.details?.isConnectionExpensive === false;
      },
    });
    return outcome === 'timeout' ? 'failed' : 'ok';
  } catch {
    return 'failed';
  }
}

TaskManager.defineTask(TASK, async () =>
  (await runInBackground()) === 'ok' ? BackgroundTask.BackgroundTaskResult.Success : BackgroundTask.BackgroundTaskResult.Failed,
);

// A silent push (13 §3.4): something changed in the company; the same run, now
TaskManager.defineTask(PUSH_TASK, async () => {
  await runInBackground();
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
  try {
    if (!(await TaskManager.isTaskRegisteredAsync(PUSH_TASK))) await Notifications.registerTaskAsync(PUSH_TASK);
  } catch {
    // Without the push the background task is the only one
  }
}

export async function unregisterSync(): Promise<void> {
  try {
    if (await TaskManager.isTaskRegisteredAsync(TASK)) await BackgroundTask.unregisterTaskAsync(TASK);
    if (await TaskManager.isTaskRegisteredAsync(PUSH_TASK)) await Notifications.unregisterTaskAsync(PUSH_TASK);
  } catch {
    // Not registered
  }
}

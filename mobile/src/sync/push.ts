/**
 * The token of the silent push of this device (13 §3.4): the Expo push token of the EAS project
 * of the app (expo.extra.eas.projectId in app.json). Without the project, or where the system
 * gives no token (a simulator, Expo Go), null: the app syncs without the push. Asked once per
 * opening; the API keeps the last one sent.
 */
import Constants from 'expo-constants';
import * as Notifications from 'expo-notifications';

let asked: Promise<string | null> | null = null;

export function pushToken(): Promise<string | null> {
  asked ??= (async () => {
    const projectId = (Constants.expoConfig?.extra as {eas?: {projectId?: string}} | undefined)?.eas?.projectId;
    if (!projectId) return null;
    try {
      // No permission is asked: the push carries no text, only data that wakes the sync
      return (await Notifications.getExpoPushTokenAsync({projectId})).data;
    } catch {
      return null;
    }
  })();
  return asked;
}

/**
 * Unlocking the app with the biometrics of the device (07 §7): a preference of the device, used
 * only with "manter conectado" (a refresh token kept in the SecureStore). Opening the app asks the
 * fingerprint or the face (or the PIN of the device) before the refresh.
 */
import AsyncStorage from '@react-native-async-storage/async-storage';
import * as LocalAuthentication from 'expo-local-authentication';
import * as SecureStore from 'expo-secure-store';

const KEY = 'decisao.biometrics';
const OPTIONS: SecureStore.SecureStoreOptions = {
  keychainAccessible: SecureStore.AFTER_FIRST_UNLOCK_THIS_DEVICE_ONLY,
};

export async function biometricsAvailable(): Promise<boolean> {
  try {
    return (await LocalAuthentication.hasHardwareAsync()) && (await LocalAuthentication.isEnrolledAsync());
  } catch {
    return false;
  }
}

export async function biometricsEnabled(): Promise<boolean> {
  try {
    const secure = await SecureStore.getItemAsync(KEY);
    if (secure !== null) return secure === '1';
    // One-time migration from legacy AsyncStorage key
    const legacy = await AsyncStorage.getItem(KEY);
    if (legacy === '1') {
      await SecureStore.setItemAsync(KEY, '1', OPTIONS).catch(() => undefined);
      await AsyncStorage.removeItem(KEY).catch(() => undefined);
      return true;
    }
    return false;
  } catch {
    return false;
  }
}

export async function setBiometricsEnabled(enabled: boolean): Promise<void> {
  await AsyncStorage.removeItem(KEY).catch(() => undefined);
  if (enabled) await SecureStore.setItemAsync(KEY, '1', OPTIONS);
  else await SecureStore.deleteItemAsync(KEY).catch(() => undefined);
}

/** Asks the biometrics (or the PIN of the device); true when the person passed. */
export async function authenticate(promptMessage: string, cancelLabel: string): Promise<boolean> {
  try {
    const result = await LocalAuthentication.authenticateAsync({promptMessage, cancelLabel});
    return result.success;
  } catch {
    return false;
  }
}

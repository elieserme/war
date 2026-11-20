/**
 * Unlocking the app with the biometrics of the device (07 §7): a preference of the device, used
 * only with "manter conectado" (a refresh token kept in the SecureStore). Opening the app asks the
 * fingerprint or the face (or the PIN of the device) before the refresh.
 */
import AsyncStorage from '@react-native-async-storage/async-storage';
import * as LocalAuthentication from 'expo-local-authentication';

const KEY = 'decisao.biometrics';

export async function biometricsAvailable(): Promise<boolean> {
  try {
    return (await LocalAuthentication.hasHardwareAsync()) && (await LocalAuthentication.isEnrolledAsync());
  } catch {
    return false;
  }
}

export async function biometricsEnabled(): Promise<boolean> {
  try {
    return (await AsyncStorage.getItem(KEY)) === '1';
  } catch {
    return false;
  }
}

export async function setBiometricsEnabled(enabled: boolean): Promise<void> {
  if (enabled) await AsyncStorage.setItem(KEY, '1');
  else await AsyncStorage.removeItem(KEY);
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

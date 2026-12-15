/**
 * "Emitir a NFC-e de cada venda" (13 §4.5): a preference of the device, off until turned on in
 * Configurações, for the user with fiscal.issue.
 */
import AsyncStorage from '@react-native-async-storage/async-storage';

const AUTO = 'decisao.nfce.auto';

/** The device issues the NFC-e of each sale */
export async function nfceAuto(): Promise<boolean> {
  try {
    return (await AsyncStorage.getItem(AUTO)) === '1';
  } catch {
    return false;
  }
}

export async function setNfceAuto(on: boolean): Promise<void> {
  await AsyncStorage.setItem(AUTO, on ? '1' : '0');
}

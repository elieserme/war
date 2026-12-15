/**
 * The certificate A1 on the phone (13 §4.6): the .pfx chosen in the files of the device
 * (expo-document-picker), read in base64 and opened with its password (shared/certificate.ts); the
 * signer of the QR codes made off-line, from the key kept in the local database (sync/contingency.ts).
 */
import * as Crypto from 'expo-crypto';
import * as DocumentPicker from 'expo-document-picker';
import * as FileSystem from 'expo-file-system/legacy';

import type {Db} from '../db/types';
import {signer} from '../shared/certificate';
import {certificateKey, unready} from '../sync/contingency';

export interface PickedFile {
  name: string;
  base64: string;
}

/** The .pfx (or .p12) chosen, or null when the user gave up */
export async function pickCertificate(): Promise<PickedFile | null> {
  const result = await DocumentPicker.getDocumentAsync({
    type: ['application/x-pkcs12', 'application/octet-stream', '*/*'],
    copyToCacheDirectory: true,
    multiple: false,
  });
  if (result.canceled || !result.assets?.length) return null;
  const asset = result.assets[0];
  try {
    const base64 = await FileSystem.readAsStringAsync(asset.uri, {encoding: FileSystem.EncodingType.Base64});
    return {name: asset.name, base64};
  } finally {
    // The copy in the cache does not stay on the phone
    await FileSystem.deleteAsync(asset.uri, {idempotent: true}).catch(() => undefined);
  }
}

/**
 * What a sale kept on the phone needs to issue its NFC-e in contingência, or null when the phone is
 * not ready (no certificate, expired, the PDV not registered yet): the NFC-e then waits for the
 * connection, as before.
 */
export async function contingencyTools(
  db: Db,
  now: Date,
): Promise<{sign: (text: string) => string; random: (bytes: Uint8Array) => Uint8Array} | null> {
  if (await unready(db, now)) return null;
  const key = await certificateKey(db);
  if (!key) return null;
  return {sign: signer(key), random: (bytes) => Crypto.getRandomValues(bytes)};
}

/**
 * The photos of the service orders waiting to go up (07 §10.5): each one is resized to 1600 px
 * (JPEG 80%) and copied into the app's own folder; the queue is the outbox of the local database
 * (13 §4.3, kind photo), which sends it by POST /service-orders/{id}/attachments in its order:
 * after the order it belongs to, when there is connection. Sent or discarded, the file is erased.
 *
 * Before the local database the queue was a list in the AsyncStorage: what is left there goes to
 * the outbox once (legacyPhotos).
 */
import AsyncStorage from '@react-native-async-storage/async-storage';
import {ImageManipulator, SaveFormat} from 'expo-image-manipulator';
import * as FileSystem from 'expo-file-system/legacy';

import type {NewItem, OutboxItem, PhotoBody} from '../sync/engine';
import {uuid7} from '../sync/uuid7';

export interface QueuedPhoto {
  id: string;
  orderId: string;
  /** file:// in the app's folder */
  uri: string;
  createdAt: number;
  /** The API refused it (the order cancelled, no longer seen): in the queue screen */
  refused: boolean;
}

const LEGACY_KEY = 'decisao.photoQueue';
const DIRECTORY = `${FileSystem.documentDirectory ?? ''}photo-queue/`;
const MAX_SIDE = 1600;

/** Resizes a photo just taken and keeps it in the app's folder: its id and file */
export async function preparePhoto(sourceUri: string, width?: number, height?: number): Promise<{id: string; uri: string}> {
  const context = ImageManipulator.manipulate(sourceUri);
  if (width && height && Math.max(width, height) > MAX_SIDE) {
    context.resize(width >= height ? {width: MAX_SIDE} : {height: MAX_SIDE});
  }
  const image = await (await context.renderAsync()).saveAsync({compress: 0.8, format: SaveFormat.JPEG});
  await FileSystem.makeDirectoryAsync(DIRECTORY, {intermediates: true}).catch(() => undefined);
  const id = uuid7();
  const uri = `${DIRECTORY}${id}.jpg`;
  await FileSystem.copyAsync({from: image.uri, to: uri});
  return {id, uri};
}

/** The outbox item of a photo of the order */
export function photoItem(orderId: string, id: string, uri: string): NewItem {
  const body: PhotoBody = {
    file: {uri, name: `${id}.jpg`, type: 'image/jpeg'},
    fields: {id, kind: 'photo', fileName: `foto-${id}.jpg`},
  };
  return {kind: 'photo', entityId: orderId, method: 'POST', path: `/service-orders/${orderId}/attachments`, body};
}

/** The photo of an outbox item, null for another kind */
export function photoOf(item: OutboxItem): QueuedPhoto | null {
  if (item.kind !== 'photo' || !item.body) return null;
  const {file} = JSON.parse(item.body) as PhotoBody;
  return {id: item.id, orderId: item.entity_id, uri: file.uri, createdAt: Date.parse(item.created_at), refused: item.status === 'conflict'};
}

/** Erases the file of a photo that went up or was discarded */
export async function deletePhotoFile(item: OutboxItem): Promise<void> {
  const photo = photoOf(item);
  if (photo) await FileSystem.deleteAsync(photo.uri, {idempotent: true});
}

/** Erases all queued unencrypted photo files on sign-out / device revocation */
export async function clearPhotoQueueDir(): Promise<void> {
  if (!FileSystem.documentDirectory) return;
  await FileSystem.deleteAsync(DIRECTORY, {idempotent: true}).catch(() => undefined);
}

interface LegacyPhoto {
  id: string;
  companyId: string;
  orderId: string;
  uri: string;
}

/**
 * The photos of the company left in the old queue, taken out of it: the caller puts them in the
 * outbox. The ones of other companies stay for when they are chosen.
 */
export async function legacyPhotos(companyId: string): Promise<LegacyPhoto[]> {
  let queue: LegacyPhoto[];
  try {
    const text = await AsyncStorage.getItem(LEGACY_KEY);
    queue = text ? (JSON.parse(text) as LegacyPhoto[]) : [];
  } catch {
    return [];
  }
  const mine = queue.filter((photo) => photo.companyId === companyId);
  if (!mine.length) return [];
  const rest = queue.filter((photo) => photo.companyId !== companyId);
  if (rest.length) await AsyncStorage.setItem(LEGACY_KEY, JSON.stringify(rest));
  else await AsyncStorage.removeItem(LEGACY_KEY);
  return mine;
}

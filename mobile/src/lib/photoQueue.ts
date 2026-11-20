/**
 * The photos of the service orders waiting to go up (07 §10.5): each one is resized to 1600 px
 * (JPEG 80%), copied into the app's own folder and listed in the AsyncStorage, then sent by
 * POST /service-orders/{id}/attachments. Without connection it stays in the queue for the next
 * try; refused by the API (the order cancelled, no longer seen) it leaves the queue.
 */
import AsyncStorage from '@react-native-async-storage/async-storage';
import {ImageManipulator, SaveFormat} from 'expo-image-manipulator';
import * as FileSystem from 'expo-file-system/legacy';

import {api} from '../api/client';
import {ApiError, NetworkError} from '../api/errors';

export interface QueuedPhoto {
  id: string;
  companyId: string;
  orderId: string;
  /** file:// in the app's folder */
  uri: string;
  createdAt: number;
}

const KEY = 'decisao.photoQueue';
const DIRECTORY = `${FileSystem.documentDirectory ?? ''}photo-queue/`;
const MAX_SIDE = 1600;

let sequence = 0;
const newId = () => `${Date.now()}-${++sequence}`;

export async function readQueue(): Promise<QueuedPhoto[]> {
  try {
    const text = await AsyncStorage.getItem(KEY);
    return text ? (JSON.parse(text) as QueuedPhoto[]) : [];
  } catch {
    return [];
  }
}

async function writeQueue(queue: QueuedPhoto[]) {
  await AsyncStorage.setItem(KEY, JSON.stringify(queue));
}

// One change of the queue at a time: an enqueue during a flush is not lost
let chain: Promise<unknown> = Promise.resolve();
function serial<T>(task: () => Promise<T>): Promise<T> {
  const next = chain.then(task, task);
  chain = next.catch(() => undefined);
  return next;
}

/** Resizes a photo just taken and puts it in the queue of the order. */
export async function enqueuePhoto(companyId: string, orderId: string, sourceUri: string, width?: number, height?: number) {
  const context = ImageManipulator.manipulate(sourceUri);
  if (width && height && Math.max(width, height) > MAX_SIDE) {
    context.resize(width >= height ? {width: MAX_SIDE} : {height: MAX_SIDE});
  }
  const image = await (await context.renderAsync()).saveAsync({compress: 0.8, format: SaveFormat.JPEG});
  await FileSystem.makeDirectoryAsync(DIRECTORY, {intermediates: true}).catch(() => undefined);
  const id = newId();
  const uri = `${DIRECTORY}${id}.jpg`;
  await FileSystem.copyAsync({from: image.uri, to: uri});
  await serial(async () => writeQueue([...(await readQueue()), {id, companyId, orderId, uri, createdAt: Date.now()}]));
}

async function forget(photo: QueuedPhoto) {
  await FileSystem.deleteAsync(photo.uri, {idempotent: true}).catch(() => undefined);
  await writeQueue((await readQueue()).filter((item) => item.id !== photo.id));
}

/** Sends one photo: true when it left the queue (sent or refused), false without connection. */
export async function sendPhoto(photo: QueuedPhoto): Promise<boolean> {
  const form = new FormData();
  // React Native sends a file of the device as {uri, name, type}
  form.append('file', {uri: photo.uri, name: `${photo.id}.jpg`, type: 'image/jpeg'} as unknown as Blob);
  form.append('kind', 'photo');
  form.append('fileName', `foto-${photo.id}.jpg`);
  try {
    await api.post(`/service-orders/${photo.orderId}/attachments`, form);
  } catch (error) {
    if (error instanceof NetworkError) return false;
    // 5xx: another try later; any 4xx will not change
    if (error instanceof ApiError && error.status >= 500) return false;
  }
  await forget(photo);
  return true;
}

/** Sends the photos of the company, oldest first, until one finds no connection; answers how many are left. */
export function flushQueue(companyId: string): Promise<number> {
  return serial(async () => {
    for (const photo of (await readQueue()).filter((item) => item.companyId === companyId)) {
      if (!(await sendPhoto(photo))) break;
    }
    return (await readQueue()).filter((item) => item.companyId === companyId).length;
  });
}

/** Signing out forgets the photos of the device (the next user cannot send them). */
export function clearQueue(): Promise<void> {
  return serial(async () => {
    await FileSystem.deleteAsync(DIRECTORY, {idempotent: true}).catch(() => undefined);
    await AsyncStorage.removeItem(KEY);
  });
}

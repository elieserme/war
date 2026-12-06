import AsyncStorage from '@react-native-async-storage/async-storage';
import * as FileSystem from 'expo-file-system/legacy';

import type {OutboxItem} from '../sync/engine';
import {deletePhotoFile, legacyPhotos, photoItem, photoOf, preparePhoto} from './photoQueue';

jest.mock('@react-native-async-storage/async-storage', () => {
  const store = new Map<string, string>();
  return {
    getItem: jest.fn(async (key: string) => store.get(key) ?? null),
    setItem: jest.fn(async (key: string, value: string) => void store.set(key, value)),
    removeItem: jest.fn(async (key: string) => void store.delete(key)),
  };
});
jest.mock('expo-file-system/legacy', () => ({
  documentDirectory: 'file:///app/',
  makeDirectoryAsync: jest.fn(async () => undefined),
  copyAsync: jest.fn(async () => undefined),
  deleteAsync: jest.fn(async () => undefined),
}));
const mockResize = jest.fn();
jest.mock('expo-image-manipulator', () => ({
  SaveFormat: {JPEG: 'jpeg'},
  ImageManipulator: {
    manipulate: () => ({
      resize: (size: object) => mockResize(size),
      renderAsync: async () => ({saveAsync: async () => ({uri: 'file:///cache/resized.jpg'})}),
    }),
  },
}));

beforeEach(() => mockResize.mockReset());

test('a photo is resized to 1600 px and copied to the app folder', async () => {
  const photo = await preparePhoto('file:///camera/1.jpg', 4000, 3000);
  expect(mockResize).toHaveBeenCalledWith({width: 1600});
  expect(photo.uri).toBe(`file:///app/photo-queue/${photo.id}.jpg`);
  expect(FileSystem.copyAsync).toHaveBeenCalledWith({from: 'file:///cache/resized.jpg', to: photo.uri});
  await preparePhoto('file:///camera/2.jpg', 800, 600);
  expect(mockResize).toHaveBeenCalledTimes(1);
});

test('a photo is an outbox item of its order, and back', async () => {
  const item = photoItem('o1', 'p1', 'file:///app/photo-queue/p1.jpg');
  expect(item).toEqual({
    kind: 'photo',
    entityId: 'o1',
    method: 'POST',
    path: '/service-orders/o1/attachments',
    body: {file: {uri: 'file:///app/photo-queue/p1.jpg', name: 'p1.jpg', type: 'image/jpeg'}, fields: {id: 'p1', kind: 'photo', fileName: 'foto-p1.jpg'}},
  });
  const stored = {
    id: 'i1',
    kind: 'photo',
    entity_id: 'o1',
    body: JSON.stringify(item.body),
    status: 'conflict',
    created_at: '2026-11-24T12:00:00.000Z',
  } as OutboxItem;
  expect(photoOf(stored)).toEqual({id: 'i1', orderId: 'o1', uri: 'file:///app/photo-queue/p1.jpg', createdAt: Date.parse('2026-11-24T12:00:00.000Z'), refused: true});
  expect(photoOf({...stored, kind: 'sales_order'})).toBeNull();
  await deletePhotoFile(stored);
  expect(FileSystem.deleteAsync).toHaveBeenCalledWith('file:///app/photo-queue/p1.jpg', {idempotent: true});
});

test('the old queue of the company is taken once; the other companies wait', async () => {
  await AsyncStorage.setItem(
    'decisao.photoQueue',
    JSON.stringify([
      {id: 'a', companyId: 'c1', orderId: 'o1', uri: 'file:///a.jpg'},
      {id: 'b', companyId: 'c2', orderId: 'o2', uri: 'file:///b.jpg'},
    ]),
  );
  expect((await legacyPhotos('c1')).map((p) => p.id)).toEqual(['a']);
  expect(await legacyPhotos('c1')).toEqual([]);
  expect((await legacyPhotos('c2')).map((p) => p.id)).toEqual(['b']);
  expect(await AsyncStorage.getItem('decisao.photoQueue')).toBeNull();
});

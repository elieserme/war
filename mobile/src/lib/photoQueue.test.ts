import AsyncStorage from '@react-native-async-storage/async-storage';
import * as FileSystem from 'expo-file-system/legacy';

import {api} from '../api/client';
import {ApiError, NetworkError} from '../api/errors';
import {clearQueue, enqueuePhoto, flushQueue, readQueue} from './photoQueue';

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
jest.mock('../api/client', () => ({api: {post: jest.fn()}}));
jest.mock('expo-secure-store', () => ({}));

const post = api.post as jest.Mock;

beforeEach(async () => {
  await clearQueue();
  post.mockReset();
  mockResize.mockReset();
});

test('a photo is resized to 1600 px, copied to the app folder and waits in the queue', async () => {
  await enqueuePhoto('c1', 'o1', 'file:///camera/1.jpg', 4000, 3000);
  expect(mockResize).toHaveBeenCalledWith({width: 1600});
  const [photo] = await readQueue();
  expect(photo).toMatchObject({companyId: 'c1', orderId: 'o1'});
  expect(photo.uri).toMatch(/^file:\/\/\/app\/photo-queue\/.+\.jpg$/);
  expect(FileSystem.copyAsync).toHaveBeenCalledWith({from: 'file:///cache/resized.jpg', to: photo.uri});
});

test('without connection the photos stay; sent, or refused by the API, they leave', async () => {
  await enqueuePhoto('c1', 'o1', 'file:///a.jpg');
  await enqueuePhoto('c1', 'o2', 'file:///b.jpg');
  await enqueuePhoto('c2', 'o3', 'file:///c.jpg');

  post.mockRejectedValueOnce(new NetworkError());
  expect(await flushQueue('c1')).toBe(2);
  expect(post).toHaveBeenCalledTimes(1);

  post.mockResolvedValueOnce({}).mockRejectedValueOnce(new ApiError(409, {status: 409, errors: {}}));
  expect(await flushQueue('c1')).toBe(0);
  expect(post.mock.calls[1][0]).toBe('/service-orders/o1/attachments');
  expect(post.mock.calls[2][0]).toBe('/service-orders/o2/attachments');
  // The other company's photo is not sent
  expect((await readQueue()).map((photo) => photo.orderId)).toEqual(['o3']);
  expect(AsyncStorage.setItem).toHaveBeenCalled();
});

/** The engine's calls through the app's API client (client.ts): the token, its refresh, problem+json */
import {request} from '../api/client';
import type {PhotoBody, SyncHttp} from './engine';

export const apiHttp: SyncHttp = {
  request: <T>(method: string, path: string, options: {query?: Record<string, string | number | undefined>; body?: unknown} = {}) =>
    request<T>(path, {method, query: options.query, body: options.body}),
  upload: <T>(path: string, photo: PhotoBody) => {
    const form = new FormData();
    // React Native's FormData takes the file of the device by its uri
    form.append('file', photo.file as unknown as Blob);
    for (const [name, value] of Object.entries(photo.fields ?? {})) form.append(name, value);
    return request<T>(path, {method: 'POST', body: form});
  },
};

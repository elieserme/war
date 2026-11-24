/** The engine's calls through the app's API client (client.ts): the token, its refresh, problem+json */
import {request} from '../api/client';
import type {SyncHttp} from './engine';

export const apiHttp: SyncHttp = {
  request: <T>(method: string, path: string, options: {query?: Record<string, string | number | undefined>; body?: unknown} = {}) =>
    request<T>(path, {method, query: options.query, body: options.body}),
  upload: <T>(path: string, file: {uri: string; name: string; type: string}) => {
    const form = new FormData();
    // React Native's FormData takes the file by its uri
    form.append('file', file as unknown as Blob);
    return request<T>(path, {method: 'POST', body: form});
  },
};

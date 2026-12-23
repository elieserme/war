import { api } from './client';

export async function saveDocument(path: string, id: string | undefined, body: unknown) {
  if (!id) return api.post<{ id: string; code: string }>(path, body);

  await api.put<void>(`${path}/${id}`, body);
  return { id, code: undefined };
}

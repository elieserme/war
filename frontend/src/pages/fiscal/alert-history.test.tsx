import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { AlertHistory } from './alert-history';

const host = document.createElement('div');
let root: Root;
const entry = {
  id: 'source',
  status: 'failed',
  createdAt: '2026-12-18T12:00:00Z',
  label: 'Certificado',
  recipient: 'one@example.invalid',
  occurrences: 1,
  attempts: 6,
  canRetry: true,
};
function mount() {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <AlertHistory base="/store" scope="company/store" />
    </QueryClientProvider>,
  );
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});
it('filters, pages and hides retry for accepted mail', async () => {
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValue({
      items: [{ ...entry, status: 'accepted', canRetry: false }],
      next: 'cursor',
    });
  mount();
  await vi.waitFor(() => expect(host.textContent).toContain(entry.recipient));
  expect(host.querySelector('form')).toBeNull();
  const select = host.querySelector('select')!;
  select.value = 'accepted';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() =>
    expect(get).toHaveBeenCalledWith('/store/alert-history?filter=accepted'),
  );
  await vi.waitFor(() =>
    expect(host.querySelector('button:last-child:not(:disabled)')).toBeTruthy(),
  );
  Array.from(host.querySelectorAll('button'))
    .find((b) => b.textContent === 'Próxima')!
    .click();
  await vi.waitFor(() =>
    expect(get).toHaveBeenCalledWith(
      '/store/alert-history?filter=accepted&before=cursor',
    ),
  );
});
it('keeps the request id when the response is lost', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({ items: [entry] });
  const post = vi
    .spyOn(api, 'post')
    .mockRejectedValueOnce(new Error('offline'))
    .mockResolvedValue({});
  mount();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
  const input = host.querySelector('input')!;
  input.value = 'Servidor restaurado';
  const submit = () =>
    host
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  submit();
  await vi.waitFor(() =>
    expect(host.querySelector('[role=alert]')).toBeTruthy(),
  );
  submit();
  await vi.waitFor(() => expect(post).toHaveBeenCalledTimes(2));
  expect(post.mock.calls[0]).toEqual([
    '/store/alert-history/source/retry',
    { id: expect.any(String), reason: input.value },
  ]);
  expect(post.mock.calls[1]).toEqual(post.mock.calls[0]);
});

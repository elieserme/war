import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { FiscalSetup } from './fiscal-setup';

const auth = vi.hoisted(() => ({ manage: true }));
vi.mock('@/auth/auth-context', () => ({
  useAuth: () => ({
    company: { id: 'company' },
    user: { id: 'user' },
    can: () => auth.manage,
  }),
}));
vi.mock('@/providers/store-provider', () => ({
  useStore: () => ({ storeId: 'store' }),
}));
const base = '/fiscal/establishments/store';
const id = '01950234-5555-7777-8888-999999999999';
const issuer = {
  cnpj: '12345678000100',
  state: 'SP',
  municipality: '3550308',
  regime: 'mei',
  stateRegistration: '123',
  municipalRegistration: null,
  serviceProvider: null,
  revision: 7,
};
let root: Root;
const host = document.createElement('div');
async function mount(manage = true) {
  auth.manage = manage;
  document.body.append(host);
  vi.spyOn(api, 'get').mockImplementation(async (path) =>
    path === base
      ? { issuer, series: [] }
      : [
          { id, platform: 'windows' },
          { id: id.slice(0, -1) + '8', revokedAt: '2026-01-01' },
          { id: 'bad' },
        ],
  );
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <FiscalSetup />
    </QueryClientProvider>,
  );
  await vi.waitFor(() =>
    expect(host.querySelector('input[name=cnpj]')).toBeTruthy(),
  );
}
afterEach(() => root.unmount());
it('keeps fiscal readers out of all write controls', async () => {
  await mount(false);
  expect(
    host.querySelectorAll('button[type=submit],input[type=password]'),
  ).toHaveLength(0);
  expect(host.querySelector('fieldset')?.disabled).toBe(true);
  expect(api.get).toHaveBeenCalledTimes(1);
});
it('sends the revision originally displayed and locks the CNPJ', async () => {
  await mount();
  const put = vi.spyOn(api, 'put').mockResolvedValue({});
  const input = host.querySelector<HTMLInputElement>('input[name=cnpj]')!;
  expect(input.readOnly).toBe(true);
  input.form!.requestSubmit();
  await vi.waitFor(() => expect(put).toHaveBeenCalledWith(base, issuer));
});
it('assigns only active UUID v7 terminals to retail series', async () => {
  await mount();
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  vi.spyOn(window, 'confirm').mockReturnValue(true);
  const select = host.querySelector<HTMLSelectElement>(
    'select[name=terminalId]',
  )!;
  await vi.waitFor(() =>
    expect(Array.from(select.options, (o) => o.value)).toEqual(['', id]),
  );
  select.value = id;
  host.querySelector<HTMLInputElement>('input[name=series]')!.value = '5';
  select.form!.requestSubmit();
  await vi.waitFor(() =>
    expect(post).toHaveBeenCalledWith(base + '/series', {
      model: 65,
      series: 5,
      environment: 'homologation',
      terminalId: id,
    }),
  );
});
it('clears the password and blocks an empty certificate upload', async () => {
  await mount();
  const put = vi.spyOn(api, 'put').mockResolvedValue({});
  const password = host.querySelector<HTMLInputElement>(
    'input[type=password]',
  )!;
  password.value = 'test-only';
  password.form!.dispatchEvent(
    new Event('submit', { bubbles: true, cancelable: true }),
  );
  await vi.waitFor(() =>
    expect(host.querySelector('[role=alert]')?.textContent).toContain(
      'não vazio',
    ),
  );
  expect(password.value).toBe('');
  expect(put).not.toHaveBeenCalled();
});

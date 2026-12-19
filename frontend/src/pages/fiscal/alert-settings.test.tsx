import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { AlertSettings } from './alert-settings';

const host = document.createElement('div');
let root: Root;
const policy = {
  revision: 2,
  enabled: true,
  recipients: ['one@example.invalid'],
  startMinute: 1320,
  endMinute: 360,
  minimumPriority: 'warning',
  categories: ['rejected', 'repeated'],
};
const settings = {
  policy,
  allowed: ['one@example.invalid', 'two@example.invalid'],
  rules: [
    { key: 'rejected', label: 'Rejeições', critical: true },
    { key: 'repeated', label: 'Tentativas', critical: false },
  ],
};
const button = () =>
  host.querySelector<HTMLButtonElement>('button[type=submit]')!;
const checks = () =>
  host.querySelectorAll<HTMLInputElement>('input[type=checkbox]');
async function mount() {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <AlertSettings base="/store" scope="tenant/company/store" />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(button()).toBeTruthy());
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});
it('saves allowed recipients, priority and overnight hours with the expected revision', async () => {
  vi.spyOn(api, 'get').mockResolvedValue(settings);
  const put = vi
    .spyOn(api, 'put')
    .mockResolvedValue({ ...settings, policy: { ...policy, revision: 3 } });
  await mount();
  expect(host.textContent).toContain('dia seguinte');
  expect(button().disabled).toBe(true);
  checks()[2].click();
  const select = host.querySelector('select')!;
  select.value = 'critical';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(checks()[4].disabled).toBe(true));
  button().click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Preferências salvas'),
  );
  expect(put).toHaveBeenCalledExactlyOnceWith('/store/alert-settings', {
    ...policy,
    recipients: settings.allowed,
    minimumPriority: 'critical',
  });
});
it('requires a recipient and reports a concurrent change instead of overwriting it', async () => {
  vi.spyOn(api, 'get').mockResolvedValue(settings);
  const put = vi
    .spyOn(api, 'put')
    .mockRejectedValue(
      new ApiError(409, { status: 409, code: 'stale_alert_settings' }),
    );
  await mount();
  checks()[1].click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Selecione pelo menos'),
  );
  expect(button().disabled).toBe(true);
  checks()[2].click();
  await vi.waitFor(() => expect(button().disabled).toBe(false));
  button().click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Outra pessoa alterou'),
  );
  expect(put).toHaveBeenCalledTimes(1);
});

it('keeps reference alerts opt-in and saves the selected category', async () => {
  const rule = { key: 'reference_products', label: 'Produtos com alterações de NCM', critical: true };
  vi.spyOn(api, 'get').mockResolvedValue({ ...settings, rules: [...settings.rules, rule] });
  const put = vi.spyOn(api, 'put').mockResolvedValue(settings);
  await mount();
  expect(host.textContent).toContain('O e-mail inclui apenas totais');
  expect(checks()[5].checked).toBe(false);
  checks()[5].click();
  await vi.waitFor(() => expect(button().disabled).toBe(false));
  button().click();
  await vi.waitFor(() => expect(put).toHaveBeenCalledWith('/store/alert-settings', {
    ...policy, categories: [...policy.categories, rule.key],
  }));
});

it('saves a stock expiry window for a tracked product', async () => {
  const rule = { key: 'stock_expiry', label: 'Estoque com validade próxima', critical: false };
  vi.spyOn(api, 'get').mockResolvedValueOnce({ ...settings, rules: [...settings.rules, rule] })
    .mockResolvedValue({ products: [{ scope: 'product', id: 'item', label: 'Produto A' }], categories: [] });
  const put = vi.spyOn(api, 'put').mockResolvedValue(settings);
  await mount();
  checks()[5].click();
  await vi.waitFor(() => expect(host.textContent).toContain('Produto A'));
  const picker = host.querySelector<HTMLSelectElement>('select[aria-label="Adicionar prazo"]')!;
  picker.value = 'product/item';
  picker.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(host.querySelector('input[type=number]')).toBeTruthy());
  button().click();
  await vi.waitFor(() => expect(put).toHaveBeenCalledWith('/store/alert-settings', {
    ...policy, categories: [...policy.categories, rule.key],
    expiryWindows: [{ scope: 'product', id: 'item', days: 30 }],
  }));
});

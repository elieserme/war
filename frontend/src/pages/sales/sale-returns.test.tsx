import { api } from '@/api/client';
import type { SaleDetail } from '@/api/sale-returns';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { SaleReturns } from './sale-returns';

let root: Root;
function show(mayReturn: boolean) {
  vi.spyOn(api, 'get').mockResolvedValue([]);
  const sale = {
    id: 's',
    code: 'V-1',
    returnedAmount: '0.00',
    items: [
      {
        id: 'a',
        description: 'Produto',
        quantity: '3.0000',
        total: '10.00',
        returnedQuantity: '0.0000',
        lots: [],
      },
    ],
  } as unknown as SaleDetail;
  const host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <SaleReturns scope="operator" sale={sale} mayReturn={mayReturn} />
    </QueryClientProvider>,
  );
}

const button = (label: string) =>
  [...document.querySelectorAll('button')].find((b) =>
    b.textContent?.includes(label),
  );
async function open() {
  await vi.waitFor(() => expect(button('Devoluções')).toBeTruthy());
  button('Devoluções')!.click();
  await vi.waitFor(() =>
    expect(document.body.textContent).toContain('Nenhuma devolução'),
  );
}

function type(element: HTMLInputElement | HTMLTextAreaElement, value: string) {
  Object.getOwnPropertyDescriptor(
    Object.getPrototypeOf(element),
    'value',
  )!.set!.call(element, value);
  element.dispatchEvent(new Event('input', { bubbles: true }));
}

afterEach(() => {
  root.unmount();
  document.body.replaceChildren();
  vi.restoreAllMocks();
});

it('reuses the same confirmed cash refund after the response is lost', async () => {
  const post = vi
    .spyOn(api, 'post')
    .mockRejectedValueOnce(new Error('Network'))
    .mockResolvedValueOnce({ amount: '3.33' });
  show(true);
  await open();
  type(document.querySelector<HTMLInputElement>('#return-a')!, '1');
  type(document.querySelector<HTMLTextAreaElement>('#return-reason')!, 'Troca');
  await vi.waitFor(() => expect(button('3,33')?.disabled).toBe(false));
  button('3,33')!.click();
  await vi.waitFor(() => expect(button('Repetir operação')).toBeTruthy());
  expect(document.querySelector('#return-a')).toBeNull();
  button('Repetir operação')!.click();
  await vi.waitFor(() => expect(post).toHaveBeenCalledTimes(2));
  expect(post.mock.calls[1]).toEqual(post.mock.calls[0]);
  expect(post.mock.calls[0]).toEqual([
    '/sales-orders/s/returns',
    {
      id: expect.stringMatching(/^[0-9a-f-]{14}7/),
      reason: 'Troca',
      expectedReturnedAmount: '0.00',
      expectedAmount: '3.33',
      items: [{ saleItemId: 'a', quantity: '1.0000' }],
    },
  ]);
});

it('keeps the history read-only without cancellation permission', async () => {
  show(false);
  await open();
  expect(button('Devolver')).toBeUndefined();
  expect(document.querySelector('#return-reason')).toBeNull();
});

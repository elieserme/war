import { createRoot } from 'react-dom/client';
import { renderToStaticMarkup } from 'react-dom/server';
import { expect, it, vi } from 'vitest';
import type { SalesOrder } from '@/api/sales';
import { PaymentDialog } from './payment-dialog';
import { PrintedSchedule } from './sale-print-page';

vi.mock('@/api/sales', async (original) => ({
  ...(await original<typeof import('@/api/sales')>()),
  usePaymentMethods: () => ({ data: [
    { id: 'pix', kind: 'pix', name: 'Pix', active: true, maxInstallments: 1 },
    { id: 'credit', kind: 'store_credit', name: 'Crediário', active: true, maxInstallments: 3, generatesReceivable: true },
  ] }),
}));

const schedule = [
  { paymentTermId: 'term', name: '15/45', dueDate: '2027-01-16', amount: '25.00' },
  { paymentTermId: 'term', name: '15/45', dueDate: '2027-02-15', amount: '75.00' },
];

it('prints only confirmed terms after completion and labels proposals', () => {
  const print = (status: string, scheduleApplied: boolean) => renderToStaticMarkup(
    <PrintedSchedule order={{ status, schedule, scheduleApplied } as SalesOrder} />,
  );
  expect(print('quote', false)).toContain('Proposta de parcelamento');
  expect(print('completed', false)).not.toContain('15/45');
  expect(print('completed', true)).toContain('Parcelamento confirmado');
  expect(print('completed', true)).toContain('75,00');
});

it('sends exactly the reviewed schedule on explicit selection', async () => {
  const host = document.createElement('div');
  document.body.appendChild(host);
  const root = createRoot(host);
  const confirm = vi.fn();
  const button = (text: string) => [...document.querySelectorAll('button')].find((node) => node.textContent?.includes(text));
  try {
    root.render(<PaymentDialog open total={10000} hasCustomer schedule={schedule} onConfirm={confirm} onOpenChange={vi.fn()} />);
    await vi.waitFor(() => expect(button('Crediário')).toBeTruthy());
    button('Crediário')!.click();
    await vi.waitFor(() => expect(document.body.textContent).toContain('Aplicar condição'));
    const choice = document.querySelector<HTMLInputElement>('input[type=checkbox]')!;
    expect(choice.checked).toBe(false);
    choice.click();
    await vi.waitFor(() => expect(choice.checked).toBe(true));
    button('Concluir venda')!.click();
    expect(confirm).toHaveBeenCalledWith([expect.objectContaining({ paymentMethodId: 'credit', amount: '100.00', installments: 2, schedule })]);
  } finally {
    root.unmount();
    host.remove();
  }
});

it('applies the schedule only to the credit row of a mixed sale', async () => {
  const host = document.createElement('div');
  document.body.appendChild(host);
  const root = createRoot(host);
  const confirm = vi.fn();
  const button = (text: string) => [...document.querySelectorAll('button')].find((node) => node.textContent?.includes(text));
  try {
    root.render(<PaymentDialog open total={10000} hasCustomer schedule={schedule} scheduleWeights={['25.0000', '75.0000']} onConfirm={confirm} onOpenChange={vi.fn()} />);
    await vi.waitFor(() => expect(button('Pix')).toBeTruthy());
    button('Pix')!.click();
    const input = () => document.querySelector<HTMLInputElement>('input[aria-label="Valor em Pix"]');
    await vi.waitFor(() => expect(input()).toBeTruthy());
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(input(), '20,02');
    input()!.dispatchEvent(new Event('input', { bubbles: true }));
    await vi.waitFor(() => expect(button('Crediário')?.disabled).toBe(false));
    button('Crediário')!.click();
    await vi.waitFor(() => expect(document.body.textContent).toContain('59,98'));
    document.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
    await vi.waitFor(() => expect(document.body.textContent).not.toContain('Sem marcar'));
    button('Concluir venda')!.click();
    expect(confirm).toHaveBeenCalledWith([
      { paymentMethodId: 'pix', amount: '20.02', installments: 1, receivedAmount: null },
      expect.objectContaining({ amount: '79.98', installments: 2, schedule: [
        { ...schedule[0], amount: '20.00' }, { ...schedule[1], amount: '59.98' },
      ] }),
    ]);
  } finally {
    root.unmount();
    host.remove();
  }
});

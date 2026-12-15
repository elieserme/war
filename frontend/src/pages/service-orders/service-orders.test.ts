import { describe, expect, it } from 'vitest';
import { moveAction, nextSteps, type ServiceOrder } from '@/api/service-orders';
import { addItem, draftToBody, emptyServiceOrder, orderToDraft, orderTotals } from './service-order-model';
import { serviceCodeWarnings, statusMessage } from './service-order-page';

describe('the moves of the board', () => {
  it('follow the transitions of the API', () => {
    expect(moveAction('open', 'diagnosing')).toEqual({ kind: 'status', to: 'diagnosing' });
    expect(moveAction('diagnosing', 'awaiting_approval')).toEqual({ kind: 'status', to: 'awaiting_approval' });
    expect(moveAction('awaiting_approval', 'approved')).toEqual({ kind: 'approval' });
    expect(moveAction('in_progress', 'completed')).toEqual({ kind: 'complete' });
    expect(moveAction('completed', 'in_progress')).toEqual({ kind: 'status', to: 'in_progress' });
  });

  it('refuse the others with a message', () => {
    expect(moveAction('diagnosing', 'open')).toMatchObject({ kind: 'invalid', message: 'A OS não vai de "Em diagnóstico" para "Aberta".' });
    expect(moveAction('open', 'completed').kind).toBe('invalid');
    expect(moveAction('awaiting_approval', 'in_progress').kind).toBe('invalid');
    expect(moveAction('awaiting_approval', 'completed').kind).toBe('invalid');
  });

  it('a refused quote is completed with what was done', () => {
    expect(moveAction('awaiting_approval', 'completed', 'rejected')).toEqual({ kind: 'complete' });
    expect(nextSteps({ status: 'awaiting_approval', approvalStatus: 'rejected' }).map((step) => step.kind)).toEqual(['approval', 'complete']);
    expect(nextSteps({ status: 'open', approvalStatus: null })).toEqual([
      { kind: 'status', to: 'diagnosing' },
      { kind: 'status', to: 'in_progress' },
    ]);
  });
});

describe('the form of a service order', () => {
  const service = { id: 's1', name: 'Diagnóstico', kind: 'service' as const, salePrice: '60.00', promoPrice: null, promoStartsAt: null, promoEndsAt: null };
  const part = { ...service, id: 'p1', name: 'Tela', kind: 'product' as const, salePrice: '232.90' };

  it('totals of parts and services, discount and other amounts', () => {
    const items = addItem(addItem(addItem([], part), service), part);
    const totals = orderTotals({ items: items.map((item) => (item.productId === 's1' ? { ...item, discount: '10' } : item)), discount: '5,90', other: '1' });
    expect(totals.products).toBe(46580);
    expect(totals.services).toBe(5000);
    expect(totals.text).toBe('510.90');
  });

  it('is the body of the API, without empty equipments', () => {
    const draft = {
      ...emptyServiceOrder(),
      customer: { id: 'c1', name: 'Ana', document: null },
      contactPhone: '(11) 98765-4321',
      reportedIssue: '  Não liga ',
      items: addItem([], part),
    };
    draft.equipments = [{ ...draft.equipments[0], equipmentType: 'Celular', brand: ' Samsung ' }, { ...draft.equipments[0], key: 'x' }];
    const body = draftToBody(draft, 'store');
    expect(body).toMatchObject({ customerId: 'c1', contactPhone: '11987654321', reportedIssue: 'Não liga', storeId: 'store', warrantyDays: 90, promisedAt: null });
    expect(body.equipments).toEqual([{ equipmentType: 'Celular', brand: 'Samsung', model: null, serialNumber: null, imei: null, accessories: null, condition: null, passwordHint: null, notes: null }]);
    expect(body.items).toEqual([{ productId: 'p1', quantity: '1', unitPrice: '232.90', discountAmount: '0', lots: [] }]);
  });

  it('comes back from an order', () => {
    const order = {
      customerId: 'c1',
      contactName: 'Ana',
      contactPhone: null,
      priority: 'high',
      serviceLocation: 'in_store',
      promisedAt: null,
      technicianId: null,
      reportedIssue: 'Não liga',
      diagnosis: null,
      customerNotes: null,
      internalNotes: null,
      equipments: [{ id: 'e1', equipmentType: 'Notebook', brand: null }],
      items: [{ id: 'i1', kind: 'service', productId: 's1', description: 'Diagnóstico', quantity: '1.0000', unitPrice: '60.00', discountAmount: '0.00' }],
      discountAmount: '0.00',
      otherAmount: '0.00',
      warrantyDays: 30,
      paymentTermId: null,
    } as unknown as ServiceOrder;
    const draft = orderToDraft(order, 'Ana Souza');
    expect(draft.customer?.name).toBe('Ana Souza');
    expect(draft.equipments[0]).toMatchObject({ id: 'e1', equipmentType: 'Notebook', brand: '' });
    expect(draft.items[0]).toMatchObject({ id: 'i1', kind: 'service', quantity: '1', unitPrice: '60,00', discount: '' });
    expect(draftToBody(draft, 's').items[0]).toMatchObject({ id: 'i1', unitPrice: '60.00' });
    expect(draft.warrantyDays).toBe('30');
  });
});

describe('the message of the status', () => {
  it('asks the approval and says when it is ready', () => {
    expect(statusMessage({ code: 'OS-000046', status: 'awaiting_approval', total: '292.90', contactName: 'Ana Souza' })).toBe(
      'Olá, Ana! O orçamento da OS OS-000046 ficou em R$ 292,90. Podemos seguir com o serviço?',
    );
    expect(statusMessage({ code: 'OS-1', status: 'completed', total: '10', contactName: null })).toMatch(/^Olá! Sua OS OS-1 está pronta para retirada/);
    expect(statusMessage({ code: 'OS-1', status: 'in_progress', total: '0', contactName: null })).toBe('Olá! Sua OS OS-1 está em execução.');
  });
});

describe('the código de serviço of the NFS-e', () => {
  const item = (kind: 'product' | 'service', description: string, serviceCode: string | null) => ({ kind, description, serviceCode }) as ServiceOrder['items'][number];

  it('warns of services without a code or with different codes', () => {
    expect(serviceCodeWarnings({ items: [item('product', 'Cabo', null)] }, null)).toEqual([]);
    expect(serviceCodeWarnings({ items: [item('service', 'Reparo', '140101'), item('service', 'Visita', null)] }, null)).toEqual([]);
    expect(serviceCodeWarnings({ items: [item('service', 'Reparo', null)] }, null)[0]).toContain('Configurações › Fiscal');
    expect(serviceCodeWarnings({ items: [item('service', 'Reparo', null)] }, '140201')[0]).toContain('código padrão 14.02.01');
    expect(serviceCodeWarnings({ items: [item('service', 'Reparo', '140101'), item('service', 'Instalação', '140601')] }, null)[0]).toContain('14.01.01, 14.06.01');
  });
});

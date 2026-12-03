import type {ServiceOrderItem, ServiceOrderPrint, ServiceOrderQuestion} from '../api/types';
import {
  activeQuestions,
  addItem,
  answersBody,
  answersError,
  emptyNewOrder,
  equipmentSummary,
  itemLines,
  itemsBody,
  itemTotals,
  missingAnswer,
  newOrderBody,
  nextSteps,
} from './serviceOrder';
import {serviceOrderReceiptHtml} from './serviceOrderReceipt';

const part = {id: 'p1', name: 'Tela', kind: 'product' as const, salePrice: '150.00', promoPrice: null, promoStartsAt: null, promoEndsAt: null};
const labor = {...part, id: 's1', name: 'Mão de obra', kind: 'service' as const, salePrice: '80.00'};

test('the next steps follow the transitions of the API', () => {
  const kinds = (status: string, approvalStatus: string | null = null) =>
    nextSteps({status: status as never, approvalStatus}).map((step) => (step.kind === 'status' ? step.to : step.kind));
  expect(kinds('open')).toEqual(['diagnosing', 'in_progress']);
  expect(kinds('diagnosing')).toEqual(['awaiting_approval', 'in_progress']);
  expect(kinds('awaiting_approval')).toEqual(['approval']);
  // A rejected quote is completed with the diagnosis
  expect(kinds('awaiting_approval', 'rejected')).toEqual(['complete']);
  expect(kinds('approved')).toEqual(['in_progress']);
  expect(kinds('in_progress')).toEqual(['awaiting_parts', 'complete']);
  expect(kinds('awaiting_parts')).toEqual(['in_progress']);
  expect(kinds('completed')).toEqual(['in_progress', 'deliver']);
  expect(kinds('delivered')).toEqual([]);
  expect(kinds('cancelled')).toEqual([]);
});

test('a part added twice is one line of 2; the totals split parts and services, in cents', () => {
  let lines = addItem([], part);
  lines = addItem(lines, part);
  lines = addItem(lines, labor);
  expect(lines.map((line) => [line.name, line.quantity])).toEqual([
    ['Tela', '2'],
    ['Mão de obra', '1'],
  ]);
  lines = lines.map((line) => (line.kind === 'service' ? {...line, discount: '10,00'} : line));
  expect(itemTotals(lines)).toEqual({products: 30000, services: 7000, total: 37000});
  expect(itemsBody(lines)).toEqual([
    {productId: 'p1', quantity: '2', unitPrice: '150.00', discountAmount: '0'},
    {productId: 's1', quantity: '1', unitPrice: '80.00', discountAmount: '10.00'},
  ]);
});

test('an item of the order keeps its id when saved again', () => {
  const item = {id: 'i1', line: 1, kind: 'product', productId: 'p1', description: 'Tela', quantity: '1.000', unitPrice: '150.00', discountAmount: '0.00', total: '150.00'};
  const [line] = itemLines([item as ServiceOrderItem]);
  expect(itemsBody([line])[0]).toEqual({id: 'i1', productId: 'p1', quantity: '1', unitPrice: '150.00', discountAmount: '0'});
});

test('the new order: the empty equipments are left out and the promised day ends at 18:00', () => {
  const order = {
    ...emptyNewOrder(),
    customer: {id: 'c1', name: 'Ana'},
    contactPhone: '(11) 98888-7777',
    reportedIssue: '  Não liga  ',
  };
  order.equipments = [{...order.equipments[0], equipmentType: 'Notebook', serialNumber: 'SN1'}, {...order.equipments[0], key: 'x'}];
  const body = newOrderBody(order, 'store1', '2026-12-01');
  expect(body.customerId).toBe('c1');
  expect(body.contactPhone).toBe('11988887777');
  expect(body.reportedIssue).toBe('Não liga');
  expect(body.equipments).toEqual([
    {equipmentType: 'Notebook', brand: null, model: null, serialNumber: 'SN1', imei: null, accessories: null, condition: null, passwordHint: null},
  ]);
  expect(new Date(body.promisedAt as string).getHours()).toBe(18);
  expect(newOrderBody(order, 'store1', null).promisedAt).toBeNull();
  // Without questions, no answers
  expect(body.answers).toEqual([]);
});

const question = (id: string, more: Partial<ServiceOrderQuestion> = {}): ServiceOrderQuestion => ({
  id,
  question: `Pergunta ${id}`,
  answerType: 'text',
  options: [],
  required: false,
  position: 0,
  active: true,
  ...more,
});
const questions = [
  question('q1', {question: 'Liga?', answerType: 'yes_no', required: true, position: 1}),
  question('q2', {question: 'Cor', answerType: 'choice', options: ['Preto', 'Branco'], position: 2}),
  question('q3', {question: 'Senha do Wi-Fi', position: 3, required: true}),
  question('q4', {question: 'Observação', position: 4}),
];

test('the questionnaire: the active questions by position, then id', () => {
  const list = [question('b', {position: 2}), question('c', {position: 1}), question('a', {position: 2}), question('x', {position: 0, active: false})];
  expect(activeQuestions(list).map((q) => q.id)).toEqual(['c', 'a', 'b']);
});

test('the answers of the body: trimmed, blank ones left out, yes or no in its words, in the order of the questions', () => {
  const answers = {q4: '  ', q3: ' abc123 ', q1: 'sim', q2: 'Preto', gone: 'resposta de pergunta que não existe mais'};
  expect(answersBody(questions, answers)).toEqual([
    {questionId: 'q1', answer: 'Sim'},
    {questionId: 'q2', answer: 'Preto'},
    {questionId: 'q3', answer: 'abc123'},
  ]);
  expect(answersBody(questions, {q1: 'NÃO'})).toEqual([{questionId: 'q1', answer: 'Não'}]);
  expect(answersBody(questions, {q1: 'Não'})).toEqual([{questionId: 'q1', answer: 'Não'}]);

  const order = {...emptyNewOrder(), answers};
  expect(newOrderBody(order, 'store1', null, questions).answers).toEqual(answersBody(questions, answers));
});

test('a required question blocks the wizard until answered', () => {
  expect(missingAnswer(questions, {})?.id).toBe('q1');
  expect(missingAnswer(questions, {q1: 'Não'})?.id).toBe('q3');
  // A blank text is not an answer
  expect(missingAnswer(questions, {q1: 'Não', q3: '   '})?.id).toBe('q3');
  expect(missingAnswer(questions, {q1: 'Não', q3: 'x'})).toBeNull();
  expect(missingAnswer([], {})).toBeNull();
});

test('a 422 of the API on the answers names the question', () => {
  const sent = answersBody(questions, {q1: 'Sim', q2: 'Preto'});
  expect(answersError({'answers[1].answer': ['Escolha uma das opções: Preto, Branco.']}, sent, questions)).toBe('Cor: Escolha uma das opções: Preto, Branco.');
  expect(answersError({answers: ['Responda a pergunta obrigatória "Senha do Wi-Fi".']}, sent, questions)).toBe('Responda a pergunta obrigatória "Senha do Wi-Fi".');
  // A question the device does not know: the message alone
  expect(answersError({'answers[5].questionId': ['Pergunta não encontrada ou inativa.']}, sent, questions)).toBe('Pergunta não encontrada ou inativa.');
  expect(answersError({customerId: ['Cliente não encontrado.']}, sent, questions)).toBeNull();
  expect(answersError({answersExtra: ['x']}, sent, questions)).toBeNull();
  expect(answersError(undefined, sent, questions)).toBeNull();
});

test('the equipment in one line', () => {
  const equipment = {id: 'e', equipmentType: 'Celular', brand: 'Moto', model: 'G', serialNumber: null, imei: '35', accessories: null, condition: null, passwordHint: null, notes: null};
  expect(equipmentSummary({equipments: [equipment, equipment]})).toBe('Celular Moto G · IMEI 35 (+1)');
  expect(equipmentSummary({equipments: []})).toBe('');
});

test('the receipt escapes the texts and is of entry until the order is delivered', () => {
  const order = {
    code: 'OS-000001',
    status: 'open',
    priority: 'normal',
    serviceLocation: 'in_store',
    openedAt: '2026-11-20T12:00:00Z',
    promisedAt: null,
    deliveredAt: null,
    contactName: 'Ana',
    contactPhone: null,
    reportedIssue: '<b>não liga</b>',
    diagnosis: null,
    solution: null,
    equipments: [],
    items: [],
    subtotalProducts: '0',
    subtotalServices: '0',
    discountAmount: '0',
    total: '0',
    customerNotes: null,
    warrantyDays: 90,
    warrantyUntil: null,
    technicianSignatureUrl: null,
    customerSignatureUrl: null,
  };
  const data = {order, company: {name: 'Loja & Cia'}, customer: null, store: {name: 'MATRIZ', openingHours: 'Seg a sex, 8h <às> 18h'}, totalInWords: 'zero reais'} as unknown as ServiceOrderPrint;
  const html = serviceOrderReceiptHtml(data);
  expect(html).toContain('Comprovante de entrada');
  expect(html).toContain('&lt;b&gt;não liga&lt;/b&gt;');
  expect(html).toContain('Loja &amp; Cia');
  expect(html).toContain('Horário: Seg a sex, 8h &lt;às&gt; 18h');
  expect(serviceOrderReceiptHtml({...data, store: {}} as unknown as ServiceOrderPrint)).not.toContain('Horário');
  expect(serviceOrderReceiptHtml({...data, order: {...data.order, status: 'delivered'}})).toContain('Comprovante de entrega');
  // The questionnaire only when it was answered
  expect(html).not.toContain('Questionário');
  const answered = serviceOrderReceiptHtml({
    ...data,
    order: {
      ...data.order,
      answers: [
        {id: 'a1', line: 1, questionId: 'q1', question: 'Liga?', answerType: 'yes_no', answer: 'Não'},
        {id: 'a2', line: 2, questionId: 'q3', question: 'Senha <do> Wi-Fi', answerType: 'text', answer: 'abc'},
      ],
    },
  });
  expect(answered).toContain('Questionário');
  expect(answered).toContain('<span class="bold">Liga?</span> Não');
  expect(answered).toContain('<span class="bold">Senha &lt;do&gt; Wi-Fi:</span> abc');
});

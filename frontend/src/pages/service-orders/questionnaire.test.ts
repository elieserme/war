import { describe, expect, it } from 'vitest';
import { activeQuestions, answersBody, answersToDraft, missingAnswers, type ServiceOrderAnswer, type ServiceOrderQuestion } from '@/api/service-orders';
import { draftToBody, emptyServiceOrder } from './service-order-model';
import { questionBody, questionSchema } from './questions-page';

const question = (id: string, patch: Partial<ServiceOrderQuestion> = {}): ServiceOrderQuestion => ({
  id,
  question: `Pergunta ${id}`,
  answerType: 'text',
  options: [],
  required: false,
  position: 0,
  active: true,
  ...patch,
});

const questions = [
  question('c', { position: 3, answerType: 'choice', options: ['Preto', 'Branco'] }),
  question('a', { position: 1, answerType: 'yes_no', required: true }),
  question('b', { position: 2 }),
  question('x', { position: 0, active: false, required: true }),
];

describe('the questionnaire of the opening', () => {
  it('asks the active questions in their order', () => {
    expect(activeQuestions(questions).map((item) => item.id)).toEqual(['a', 'b', 'c']);
  });

  it('sends only what was answered, trimmed, in the order of the questionnaire', () => {
    expect(answersBody(questions, { c: 'Preto', b: '  ', a: 'Sim', x: 'ignored' })).toEqual([
      { questionId: 'a', answer: 'Sim' },
      { questionId: 'c', answer: 'Preto' },
    ]);
  });

  it('keeps the answers of questions no longer asked', () => {
    const stored = [{ id: '1', line: 1, questionId: 'x', question: 'Antiga', answerType: 'text', answer: 'Sim' }] as ServiceOrderAnswer[];
    expect(answersToDraft(stored)).toEqual({ x: 'Sim' });
    expect(answersBody(questions, { a: 'Não' }, stored)).toEqual([
      { questionId: 'a', answer: 'Não' },
      { questionId: 'x', answer: 'Sim' },
    ]);
  });

  it('knows the required questions still blank (the inactive ones are not asked)', () => {
    expect(missingAnswers(questions, {}).map((item) => item.id)).toEqual(['a']);
    expect(missingAnswers(questions, { a: ' ' }).map((item) => item.id)).toEqual(['a']);
    expect(missingAnswers(questions, { a: 'Sim' })).toEqual([]);
  });

  it('goes in the body of the order only when known (a PUT without it keeps the answers)', () => {
    const draft = { ...emptyServiceOrder(), reportedIssue: 'Não liga' };
    expect(draftToBody(draft, 'store')).not.toHaveProperty('answers');
    expect(draftToBody(draft, 'store', [{ questionId: 'a', answer: 'Sim' }]).answers).toEqual([{ questionId: 'a', answer: 'Sim' }]);
  });
});

describe('the register of a question', () => {
  const values = { question: ' Cor? ', answerType: 'choice' as const, options: [{ value: ' Preto ' }, { value: '' }, { value: 'Branco' }], required: true, position: '2', active: true };

  it('a choice has 2 to 20 distinct options', () => {
    expect(questionSchema.safeParse(values).success).toBe(true);
    expect(questionSchema.safeParse({ ...values, options: [{ value: 'Preto' }] }).success).toBe(false);
    expect(questionSchema.safeParse({ ...values, options: [{ value: 'Preto' }, { value: 'preto' }] }).success).toBe(false);
    expect(questionSchema.safeParse({ ...values, answerType: 'yes_no', options: [] }).success).toBe(true);
    expect(questionSchema.safeParse({ ...values, position: '-1' }).success).toBe(false);
  });

  it('sends the options of a choice only', () => {
    expect(questionBody(values)).toEqual({ question: 'Cor?', answerType: 'choice', options: ['Preto', 'Branco'], required: true, position: 2, active: true });
    expect(questionBody({ ...values, answerType: 'text' }).options).toEqual([]);
  });
});

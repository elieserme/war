import { describe, expect, it } from 'vitest';
import { canReply, filesProblem, formatSize, messageForm } from './support';

const file = (name: string, size: number, type: string) => ({ name, size, type });
const DAY = 24 * 60 * 60 * 1000;

describe('support', () => {
  it('takes up to 5 images or PDFs of 10 MB in all', () => {
    expect(filesProblem([])).toBeNull();
    expect(filesProblem([file('a.png', 1000, 'image/png'), file('b.pdf', 10 * 1024 * 1024 - 1000, 'application/pdf')])).toBeNull();
    expect(filesProblem(Array.from({ length: 6 }, (_, i) => file(`${i}.png`, 10, 'image/png')))).toBe('Envie no máximo 5 arquivos.');
    expect(filesProblem([file('big.png', 10 * 1024 * 1024 + 1, 'image/png')])).toBe('Os arquivos devem somar até 10 MB.');
    expect(filesProblem([file('a.pdf', 6 * 1024 * 1024, 'application/pdf'), file('b.pdf', 6 * 1024 * 1024, 'application/pdf')])).toBe('Os arquivos devem somar até 10 MB.');
    expect(filesProblem([file('empty.pdf', 0, 'application/pdf')])).toBe('empty.pdf está vazio.');
    expect(filesProblem([file('notes.txt', 10, 'text/plain')])).toContain('notes.txt');
  });

  it('takes a reply while open, and within the days to reopen a closed ticket', () => {
    const now = Date.parse('2026-11-19T12:00:00Z');
    expect(canReply({ status: 'waiting_user', reopenUntil: null }, now)).toBe(true);
    expect(canReply({ status: 'closed', reopenUntil: new Date(now + DAY).toISOString() }, now)).toBe(true);
    expect(canReply({ status: 'closed', reopenUntil: new Date(now - 1).toISOString() }, now)).toBe(false);
    expect(canReply({ status: 'closed', reopenUntil: null }, now)).toBe(false);
  });

  it('sends the fields and the files as multipart', () => {
    const form = messageForm({ body: 'Oi' }, [new File(['x'], 'a.png', { type: 'image/png' }), new File(['y'], 'b.pdf', { type: 'application/pdf' })]);
    expect(form.get('body')).toBe('Oi');
    expect((form.getAll('files') as File[]).map((each) => each.name)).toEqual(['a.png', 'b.pdf']);
  });

  it('formats the sizes', () => {
    expect(formatSize(12)).toBe('12 B');
    expect(formatSize(340 * 1024)).toBe('340 KB');
    expect(formatSize(1.25 * 1024 * 1024)).toBe('1,3 MB');
  });
});

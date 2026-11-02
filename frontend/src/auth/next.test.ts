import { describe, expect, it } from 'vitest';
import { safeNext } from './next';

describe('safeNext', () => {
  it.each([
    [null, '/'],
    ['', '/'],
    ['/sales/orders?page=2', '/sales/orders?page=2'],
    ['https://evil.example', '/'],
    ['//evil.example', '/'],
    ['/\\evil.example', '/'],
    ['/auth/signin', '/'],
    ['javascript:alert(1)', '/'],
  ])('%s -> %s', (next, expected) => expect(safeNext(next)).toBe(expected));
});

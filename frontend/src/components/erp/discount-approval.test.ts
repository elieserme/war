import { describe, expect, it } from 'vitest';
import { approvalValid } from './discount-approval';

describe('discount approval', () => {
  const at = (iso: string) => ({ approvalToken: 't', approvedBy: 'm', approverName: 'Gerente', expiresAt: iso });
  it('holds until a minute before it expires', () => {
    const now = Date.parse('2026-12-12T12:00:00Z');
    expect(approvalValid(null, now)).toBe(false);
    expect(approvalValid(at('2026-12-12T12:05:00Z'), now)).toBe(true);
    expect(approvalValid(at('2026-12-12T12:00:30Z'), now)).toBe(false);
  });
});

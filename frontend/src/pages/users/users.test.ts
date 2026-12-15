import { describe, expect, it } from 'vitest';
import { memberBody, type Member } from './users-page';

const member: Member = {
  id: 'm1',
  user: { id: 'u1', name: 'Bruno', email: 'bruno@exemplo.com.br', mfaEnabled: false, socialLoginEnabled: true, socialProviders: [] },
  roles: [{ id: 'r-seller', code: 'seller', name: 'Vendedor' }],
  storeIds: ['s1'],
  status: 'active',
  isOwner: false,
  jobTitle: 'Vendedor externo',
  commissionPercent: '2.5000',
  defaultStoreId: 's1',
  joinedAt: '2026-08-13T12:00:00Z',
};

describe('memberBody', () => {
  it('keeps the member whole when blocking (PUT replaces every field)', () => {
    expect(memberBody(member, { status: 'suspended' })).toEqual({
      roleIds: ['r-seller'],
      storeIds: ['s1'],
      status: 'suspended',
      jobTitle: 'Vendedor externo',
      commissionPercent: '2.5000',
      defaultStoreId: 's1',
    });
  });

  it('leaves out the empty optional fields', () => {
    const body = memberBody({
      ...member,
      jobTitle: null,
      defaultStoreId: null,
    });
    expect(body.jobTitle).toBeUndefined();
    expect(body.defaultStoreId).toBeUndefined();
    expect(body.status).toBe('active');
  });
});

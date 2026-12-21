import { describe, expect, it } from 'vitest';
import { monthlyBanner } from '@/components/erp/subscription-banner';
import { bannerOf, daysLeft, type Subscription } from './billing-page';

it('shows the seven-day deadline in São Paulo and clears the warning after settlement', () => {
  const access = {
    dueAt: '2026-12-25T01:00:00Z',
    readOnlyAt: '2027-01-01T01:00:00Z',
  };
  const grace = monthlyBanner({ ...access, status: 'grace' });
  expect(grace?.text).toContain('24/12/2026');
  expect(grace?.text).toContain('31/12/2026');
  expect(grace?.danger).toBe(false);
  expect(monthlyBanner({ ...access, status: 'read_only' })?.danger).toBe(true);
  expect(monthlyBanner({ status: 'current' })).toBeNull();
});

const DAY = 24 * 60 * 60 * 1000;
const now = Date.parse('2026-11-16T12:00:00Z');
const plan = {
  id: 'p',
  code: 'essencial',
  name: 'Essencial',
  description: null,
  price: '79.90',
  maxUsers: 3,
  maxStores: 1,
  maxFiscalDocuments: null,
  isDefault: true,
};
const sub = (over: Partial<Subscription>): Subscription => ({
  status: 'trialing',
  readOnly: false,
  plan,
  nextPlan: null,
  trialEndsAt: null,
  periodStart: null,
  periodEnd: null,
  usage: { users: 1, stores: 1, fiscalDocuments: 0 },
  ...over,
});

describe('the subscription banner', () => {
  it('counts whole days, never below zero', () => {
    expect(daysLeft(new Date(now + 2.5 * DAY).toISOString(), now)).toBe(3);
    expect(daysLeft(new Date(now - DAY).toISOString(), now)).toBe(0);
    expect(daysLeft(null, now)).toBe(0);
  });

  it('stays hidden in the start of the trial and when paid', () => {
    expect(
      bannerOf(
        sub({ trialEndsAt: new Date(now + 10 * DAY).toISOString() }),
        now,
      ),
    ).toBeNull();
    expect(bannerOf(sub({ status: 'active' }), now)).toBeNull();
    expect(bannerOf(undefined, now)).toBeNull();
  });

  it('warns in the last 3 days of the trial', () => {
    expect(
      bannerOf(sub({ trialEndsAt: new Date(now + 3 * DAY).toISOString() }), now)
        ?.title,
    ).toBe('O teste grátis acaba em 3 dias');
    expect(
      bannerOf(sub({ trialEndsAt: new Date(now + DAY / 2).toISOString() }), now)
        ?.title,
    ).toBe('O teste grátis acaba amanhã');
  });

  it('alerts when read only or past due', () => {
    expect(
      bannerOf(sub({ status: 'read_only', readOnly: true }), now),
    ).toMatchObject({ danger: true, title: 'Empresa somente leitura' });
    expect(bannerOf(sub({ status: 'past_due' }), now)?.danger).toBe(true);
  });

  it('offers to pay the open invoice', () => {
    const invoice = {
      id: 'i',
      number: 7,
      total: '79.90',
      dueAt: new Date(now + 2 * DAY).toISOString(),
    } as Subscription['openInvoice'];
    const banner = bannerOf(
      sub({
        trialEndsAt: new Date(now + 2 * DAY).toISOString(),
        openInvoice: invoice,
      }),
      now,
    );
    expect(banner?.pay).toBe(true);
    expect(banner?.text).toContain('A fatura 7');
    expect(
      bannerOf(sub({ status: 'past_due', openInvoice: invoice }), now)?.text,
    ).toContain('venceu');
  });
});

describe('the price of a plan', () => {
  it('says Grátis for the free plan', async () => {
    const { planPrice } = await import('./billing-page');
    expect(planPrice('0.00')).toBe('Grátis');
    expect(planPrice('499.00')).toMatch(/499,00 por mês$/);
  });
});

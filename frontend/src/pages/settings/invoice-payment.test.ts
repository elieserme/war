import { describe, expect, it } from 'vitest';
import { paymentBody } from './invoice-payment';

describe('the payment of the Brick', () => {
  it('sends the token of a card, never its amount', () => {
    const body = paymentBody('credit_card', {
      payment_method_id: 'master',
      token: 'abc123token',
      issuer_id: 25,
      payer: {
        email: 'dono@loja.test',
        identification: { type: 'CPF', number: '12345678909' },
      },
    });
    expect(body).toEqual({
      paymentMethodId: 'master',
      token: 'abc123token',
      issuerId: '25',
      payer: {
        email: 'dono@loja.test',
        identification: { type: 'CPF', number: '12345678909' },
      },
    });
    expect(body).not.toHaveProperty('transaction_amount');
  });

  it('makes a Pix of bank_transfer', () => {
    expect(
      paymentBody('bank_transfer', {
        payment_method_id: 'pix',
        payer: { email: '' },
      }),
    ).toEqual({
      paymentMethodId: 'pix',
      payer: { email: undefined, identification: undefined },
    });
  });
});

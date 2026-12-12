import { describe, expect, it } from 'vitest';
import { rulesBody, rulesValues } from './company-rules';

describe('company rules', () => {
  it('shows the percent in pt-BR and sends it as a decimal string', () => {
    const values = rulesValues({ maxDiscountPercentWithoutApproval: '12.50', quoteValidityDays: 15, defaultWarrantyDays: 90, allowNegativeStock: true, requireCashSession: false });
    expect(values).toEqual({ maxDiscountPercentWithoutApproval: '12,5', quoteValidityDays: '15', defaultWarrantyDays: '90', allowNegativeStock: true, requireCashSession: false });
    expect(rulesBody(values)).toEqual({ maxDiscountPercentWithoutApproval: '12.5', quoteValidityDays: 15, defaultWarrantyDays: 90, allowNegativeStock: true, requireCashSession: false });
  });
});

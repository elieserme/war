import { describe, expect, it } from 'vitest';
import { companyBody, companyValues, type Company } from './company-page';

const company: Company = {
  id: '11222333000181',
  cnpj: '11222333000181',
  legalName: 'Loja A Ltda',
  tradeName: 'Loja A',
  taxRegime: 'simples_nacional',
  stateRegistration: null,
  municipalRegistration: '12345',
  cnae: '4751201',
  website: null,
  email: 'contato@loja.com.br',
  phone: '11999990000',
  zipCode: '01001000',
  street: 'Praça da Sé',
  number: '1',
  complement: null,
  district: 'Sé',
  city: 'São Paulo',
  cityIbgeCode: '3550308',
  state: 'SP',
  logoUrl: null,
  logoThumbUrl: null,
};

describe('the company form', () => {
  it('shows the phone and the CEP with their masks, empty fields as ""', () => {
    const values = companyValues(company);
    expect(values.phone).toBe('(11) 99999-0000');
    expect(values.zipCode).toBe('01001-000');
    expect(values.stateRegistration).toBe('');
    expect(values.municipalRegistration).toBe('12345');
    expect(values.cnae).toBe('4751-2/01');
    expect(values.website).toBe('');
  });

  it('sends the masks out, blank fields as null and the UF in capitals', () => {
    const body = companyBody({
      ...companyValues(company),
      complement: '  ',
      state: 'sp',
      email: ' contato@loja.com.br ',
      website: ' loja.com.br ',
    });
    expect(body).toMatchObject({
      phone: '11999990000',
      zipCode: '01001000',
      complement: null,
      stateRegistration: null,
      municipalRegistration: '12345',
      state: 'SP',
      email: 'contato@loja.com.br',
      cnae: '4751201',
      website: 'https://loja.com.br',
    });
    expect(body).not.toHaveProperty('cnpj');
  });
});

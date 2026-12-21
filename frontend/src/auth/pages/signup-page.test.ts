import { expect, it } from 'vitest';
import { taxRegimes } from '@/api/enrollment';
import { toSignUpRequest } from './signup-page';

it.each(taxRegimes)('sends the enrollment fields accepted by the API for %s', (taxRegime) => {
  const request = toSignUpRequest({
    cnpj: '11.222.333/0001-81',
    legalName: ' Demo Ltda ',
    tradeName: ' Demo ',
    taxRegime,
    stateRegistration: '',
    companyEmail: '',
    companyPhone: '',
    zipCode: '00000-000',
    street: ' Rua Teste ',
    number: '',
    complement: '',
    district: ' Centro ',
    city: ' Teste ',
    cityIbgeCode: '',
    state: 'SP',
    name: ' Teste ',
    email: ' demo@example.invalid ',
    phone: '',
    password: 'TestOnly123!',
    confirmation: 'TestOnly123!',
    acceptTerms: true,
  });
  expect(JSON.parse(JSON.stringify(request))).toEqual({
    company: {
      cnpj: '11222333000181',
      legalName: 'Demo Ltda',
      tradeName: 'Demo',
      taxRegime,
      address: {zipCode: '00000000', street: 'Rua Teste', district: 'Centro', city: 'Teste', state: 'SP'},
    },
    user: {name: 'Teste', email: 'demo@example.invalid', password: 'TestOnly123!', acceptTerms: true},
  });
});

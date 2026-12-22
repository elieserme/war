import {companyPayload} from './companyForm';

it('normalizes the CNPJ and sends no subscription or document on rename', () => {
  const names = {legalName: 'Empresa', tradeName: 'Loja'};
  expect(companyPayload(true, '12.abc.345/01de-35', ' Empresa ', 'Loja', 'mei')).toEqual({
    ...names, cnpj: '12ABC34501DE35', taxRegime: 'mei',
  });
  expect(companyPayload(false, '123', 'Empresa', 'Loja', 'mei')).toEqual(names);
  expect(companyPayload(true, '123', 'Empresa', 'Loja', 'mei')).toBeNull();
  expect(companyPayload(false, '', ' ', 'Loja', '')).toBeNull();
});

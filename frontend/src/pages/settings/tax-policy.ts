export type Product = {
  id: string;
  name: string;
  sku: string;
  kind: string;
  ncm?: string;
  cest?: string;
  origin?: number;
  serviceCode?: string;
};
export type Issuer = { state: string; regime: string };
export const taxes = {
  icms: 'ICMS',
  ipi: 'IPI',
  iss: 'ISS',
  pis: 'PIS',
  cofins: 'COFINS',
  ibs_state: 'IBS estadual',
  ibs_city: 'IBS municipal',
  cbs: 'CBS',
};
export type Tax = keyof typeof taxes;
export const classified = (tax: Tax) =>
  ['ibs_state', 'ibs_city', 'cbs'].includes(tax);
export function available(service: boolean) {
  return (Object.keys(taxes) as Tax[]).filter((t) =>
    service ? t !== 'icms' && t !== 'ipi' : t !== 'iss',
  );
}
export function classification(p: Product) {
  return p.kind === 'service' ? p.serviceCode : p.ncm;
}
function fields(data: FormData) {
  const text = (name: string) => String(data.get(name) ?? '').trim();
  const num = (name: string) => Number(text(name));
  return { text, num };
}
function context(data: FormData, p: Product) {
  const { text } = fields(data);
  const service = p.kind === 'service';
  return {
    operation: service ? 'service' : 'sale',
    destination: text('destination'),
    recipient: text('recipient'),
    municipality: service ? text('municipality') : null,
  };
}
export function policy(data: FormData, p: Product, issuer: Issuer) {
  const { text, num } = fields(data);
  const service = p.kind === 'service';
  const scenario = {
    state: issuer.state,
    regime: issuer.regime,
    ...context(data, p),
    classification: classification(p),
    origin: service ? null : p.origin,
    cest: service ? null : p.cest || null,
  };
  const components = available(service)
    .filter((t) => data.has(t))
    .map((t) => ({
      tax: t,
      code: text(t + 'Code'),
      rate: num(t + 'Rate'),
      reduction: num(t + 'Reduction'),
      includeFreight: !service && data.has(t + 'Freight'),
      includeOther: !service && data.has(t + 'Other'),
      taxClass: classified(t) ? text(t + 'Class') : null,
    }));
  if (!components.length) throw new Error('Selecione pelo menos um tributo.');
  if (
    !service &&
    !text('cfop').startsWith(issuer.state === scenario.destination ? '5' : '6')
  )
    throw new Error('Confira o primeiro dígito do CFOP para a UF de destino.');
  if (text('end') && text('end') <= text('start'))
    throw new Error('O fim da vigência deve ser posterior ao início.');
  return {
    scenario,
    components,
    cfop: service ? null : text('cfop'),
    validFrom: text('start'),
    validUntil: text('end') || null,
    reference: text('reference'),
  };
}
export function assessment(data: FormData, p: Product, id: string) {
  const { text, num } = fields(data);
  const service = p.kind === 'service';
  return {
    id,
    ...context(data, p),
    productId: p.id,
    variantId: text('variant') || null,
    competence: text('competence'),
    amounts: {
      quantity: num('quantity'),
      unitPrice: num('unitPrice'),
      discount: num('discount'),
      freight: service ? 0 : num('freight'),
      other: service ? 0 : num('other'),
    },
  };
}

import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { operationId } from '../fiscal/fiscal-next';
import {
  assessment,
  available,
  classification,
  classified,
  policy,
  taxes,
  type Issuer,
  type Product,
  type Tax,
} from './tax-policy';

type Props = { scope: string; base: string; issuer: Issuer; states: string[] };
type Rule = { id: string; version: number; policy: ReturnType<typeof policy> };
export type Snapshot = {
  id: string;
  input: ReturnType<typeof assessment>;
  item: Product;
  variant: { sku: string };
  rule: Rule;
  gross: number;
  algorithm: string;
  components: {
    tax: Tax;
    code: string;
    basis: number;
    deduction: number;
    rate: number;
    amount: number;
  }[];
};
const grid =
  'grid gap-3 sm:grid-cols-2 lg:grid-cols-3 [&_select]:block [&_select]:w-full [&_select]:rounded-md [&_select]:border [&_select]:p-2';
const money = new Intl.NumberFormat('pt-BR', {
  style: 'currency',
  currency: 'BRL',
});
export const recipients: Record<string, string> = {
  consumer: 'Consumidor',
  taxpayer: 'Contribuinte',
  exempt: 'Isento',
};
export const problems: Record<string, string> = {
  issuer_missing: 'Cadastre o emitente deste estabelecimento.',
  provider_missing: 'Configure o provedor nacional de NFS-e.',
  unsupported_items: 'Confira a categoria dos itens e o frete desta venda.',
  unsupported_sale:
    'Confira a conclusão da venda, as devoluções e as despesas adicionais.',
  source_mismatch: 'Confira os itens e os totais da venda.',
  unsupported_freight: 'Não foi possível ratear os acréscimos.',
  classification_invalid: 'Confira a origem da mercadoria.',
  fiscal_not_found: 'Item indisponível para cálculo.',
  item_unavailable: 'Item indisponível para cálculo.',
  tax_rule_missing:
    'Nenhuma regra vigente para esta classificação, competência e destino.',
  tax_rule_incomplete: 'A regra não define o tratamento das outras despesas.',
  missing_variant: 'Selecione uma variação ativa.',
  invalid_item: 'Confira os valores, o desconto e a competência.',
  classification_missing:
    'Complete a classificação fiscal no cadastro do item.',
  tax_period_conflict: 'Já existe uma versão com vigência conflitante.',
  invalid_tax_rule:
    'Confira a classificação, os códigos, as alíquotas e a vigência.',
};
export function explain(e: unknown) {
  if (e instanceof ApiError) {
    const { code } = e.problem as { code?: string };
    return (
      problems[code ?? ''] ??
      (e.status === 404
        ? 'Registro não encontrado neste estabelecimento.'
        : errorMessage(e))
    );
  }
  return e instanceof Error && !(e instanceof TypeError)
    ? e.message
    : errorMessage(e);
}
function RuleView({ rule }: { rule: Rule }) {
  const {
    scenario: s,
    components,
    reference,
    validFrom,
    validUntil,
    cfop,
  } = rule.policy;
  return (
    <details className="rounded-md border p-3 break-words">
      <summary className="cursor-pointer">
        {s.operation === 'service' ? 'Serviço' : 'NCM'} {s.classification} ·{' '}
        {s.state} → {s.destination} · {recipients[s.recipient]} · v
        {rule.version} · Desde {validFrom}
      </summary>
      <p>
        {s.regime === 'mei' ? 'MEI' : 'Simples Nacional'} ·{' '}
        {cfop
          ? 'CFOP ' +
            cfop +
            ' · Origem ' +
            s.origin +
            ' · CEST ' +
            (s.cest ?? '—')
          : 'Município ' + s.municipality}{' '}
        · {validUntil ? 'Fim exclusivo ' + validUntil : 'Sem fim informado'}
      </p>
      {components.map((c) => (
        <p key={c.tax}>
          {taxes[c.tax]} · {c.code} {c.taxClass} · {c.rate}% · Redução{' '}
          {c.reduction}% · Frete {c.includeFreight ? 'incluído' : 'excluído'} ·
          Outras despesas{' '}
          {c.includeOther == null
            ? 'indefinidas'
            : c.includeOther
              ? 'incluídas'
              : 'excluídas'}
        </p>
      ))}
      <p>Referência · {reference}</p>
    </details>
  );
}
export function Result({ data, saved }: { data: Snapshot; saved: boolean }) {
  const a = data.input.amounts;
  return (
    <section className="space-y-2 rounded-lg border p-4">
      <h3 className="font-semibold">
        {saved ? 'Simulação arquivada' : 'Prévia sem gravação'} ·{' '}
        {data.item.name} · {data.variant.sku}
      </h3>
      {saved && (
        <p className="select-all break-all">
          ID <span>{data.id}</span>
        </p>
      )}
      <p>
        {data.input.competence} · {a.quantity} × {a.unitPrice} · Bruto{' '}
        {money.format(data.gross)} · Desconto {money.format(a.discount)} · Frete{' '}
        {money.format(a.freight)} · Outras despesas {money.format(a.other ?? 0)}
      </p>
      <div className="overflow-x-auto">
        <table className="w-full text-right text-sm">
          <thead>
            <tr>
              {[
                'Tributo',
                'Código',
                'Dedução',
                'Base',
                'Alíquota',
                'Valor',
              ].map((h) => (
                <th key={h}>{h}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {data.components.map((c) => (
              <tr key={c.tax}>
                <td>{taxes[c.tax]}</td>
                <td>{c.code}</td>
                <td>{money.format(c.deduction)}</td>
                <td>{money.format(c.basis)}</td>
                <td>{c.rate}%</td>
                <td>{money.format(c.amount)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <RuleView rule={data.rule} />
      <small>Algoritmo {data.algorithm} · Sem emissão fiscal</small>
    </section>
  );
}
function ComponentFields({ tax, service }: { tax: Tax; service: boolean }) {
  const [on, set] = useState(false);
  const digits = classified(tax) || tax === 'icms' ? 3 : 2;
  return (
    <div className="space-y-2 border-b py-2">
      <label>
        <input
          name={tax}
          type="checkbox"
          checked={on}
          onChange={(e) => set(e.target.checked)}
        />{' '}
        {taxes[tax]}
      </label>
      {on && (
        <div className={grid}>
          <label>
            Código
            <Input
              name={tax + 'Code'}
              required
              maxLength={tax === 'iss' ? 20 : digits}
              pattern={tax === 'iss' ? undefined : '[0-9]{' + digits + '}'}
            />
          </label>
          {classified(tax) && (
            <label>
              cClassTrib
              <Input name={tax + 'Class'} required pattern="[0-9]{6}" />
            </label>
          )}
          <label>
            Alíquota (%)
            <Input
              name={tax + 'Rate'}
              type="number"
              required
              min={0}
              max={100}
              step="0.000001"
            />
          </label>
          <label>
            Redução (%)
            <Input
              name={tax + 'Reduction'}
              type="number"
              required
              min={0}
              max={100}
              step="0.000001"
              defaultValue={0}
            />
          </label>
          {!service && (
            <>
              <label>
                <input type="checkbox" name={tax + 'Freight'} /> Incluir frete
              </label>
              <label>
                <input type="checkbox" name={tax + 'Other'} /> Incluir outras
                despesas
              </label>
            </>
          )}
        </div>
      )}
    </div>
  );
}
function Workspace({
  scope,
  base,
  issuer,
  states,
  product: p,
  editing,
  refresh,
}: { product: Product; editing: boolean; refresh: () => void } & Props) {
  const { can } = useAuth();
  const service = p.kind === 'service';
  const variants = useQuery({
    queryKey: ['tax-variants', scope, p.id],
    enabled: !editing,
    queryFn: () =>
      api.get<{ id: string; sku: string }[]>('/variants', {
        productId: p.id,
        active: true,
        size: 1000,
      }),
  });
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [published, setPublished] = useState<Rule>();
  const [result, setResult] = useState<{ data: Snapshot; saved: boolean }>();
  const request = useRef({ key: '', id: '' });
  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (busy) return;
    const data = new FormData(e.currentTarget);
    const save =
      (e.nativeEvent as SubmitEvent).submitter?.getAttribute('value') ===
      'save';
    setError('');
    setResult(undefined);
    setBusy(true);
    try {
      if (editing) {
        if (!can('fiscal.manage')) return;
        const body = policy(data, p, issuer);
        if (
          !window.confirm(
            'Publicar para TODOS os itens com esta classificação e cenário a partir de ' +
              body.validFrom +
              '? Uma alteração futura exige nova versão.',
          )
        )
          return;
        setPublished(await api.post<Rule>(base + '/rules', body));
        refresh();
      } else {
        if (save && !can('fiscal.issue')) return;
        const input = assessment(data, p, '');
        const key = JSON.stringify(input);
        if (request.current.key !== key)
          request.current = { key, id: operationId() };
        input.id = request.current.id;
        const snapshot = await api.post<Snapshot>(
          base + (save ? '/calculations' : '/simulate'),
          input,
        );
        setResult({ data: snapshot, saved: save });
        if (!save) request.current = { key: '', id: '' };
      }
    } catch (err) {
      setError(explain(err));
    } finally {
      setBusy(false);
    }
  }
  if (
    !classification(p) ||
    (!service && (!/^\d{8}$/.test(p.ncm ?? '') || p.origin == null))
  )
    return (
      <p role="alert">
        Complete a classificação fiscal do item antes de continuar.
      </p>
    );
  if (published)
    return (
      <div role="status">
        Versão publicada.
        <RuleView rule={published} />
      </div>
    );
  return (
    <form
      className="space-y-3"
      onSubmit={(e) => void submit(e)}
      onChange={() => {
        setResult(undefined);
        setError('');
      }}
    >
      <p>
        {service
          ? 'Serviço ' + p.serviceCode
          : 'NCM ' +
            p.ncm +
            ' · Origem ' +
            p.origin +
            ' · CEST ' +
            (p.cest || '—')}
      </p>
      <fieldset disabled={busy} className="space-y-3">
        <div className={grid}>
          <label>
            UF de destino
            <select name="destination" defaultValue={issuer.state}>
              {states.map((s) => (
                <option key={s}>{s}</option>
              ))}
            </select>
          </label>
          <label>
            Destinatário
            <select name="recipient" required defaultValue="">
              <option value="">Selecione</option>
              {Object.entries(recipients)
                .filter(([v]) => !service || v !== 'exempt')
                .map(([v, t]) => (
                  <option key={v} value={v}>
                    {t}
                  </option>
                ))}
            </select>
          </label>
          {service && (
            <label>
              Município · IBGE
              <Input name="municipality" required pattern="[0-9]{7}" />
            </label>
          )}
          {editing ? (
            <>
              <label>
                Início da vigência
                <Input required type="date" name="start" />
              </label>
              <label>
                Fim exclusivo (opcional)
                <Input type="date" name="end" />
              </label>
              {!service && (
                <label>
                  CFOP
                  <Input name="cfop" required pattern="[56][0-9]{3}" />
                </label>
              )}
              <label>
                Referência
                <Input required name="reference" maxLength={500} />
              </label>
            </>
          ) : (
            <>
              <label>
                Competência
                <Input required type="date" name="competence" />
              </label>
              <label>
                Variação
                <select name="variant">
                  <option value="">Padrão</option>
                  {variants.data?.map((v) => (
                    <option key={v.id} value={v.id}>
                      {v.sku}
                    </option>
                  ))}
                </select>
              </label>
              <label>
                Quantidade
                <Input
                  name="quantity"
                  type="number"
                  min="0.0001"
                  max={100000000}
                  step="0.0001"
                  required
                  defaultValue={1}
                />
              </label>
              <label>
                Preço unitário (R$)
                <Input
                  name="unitPrice"
                  type="number"
                  min={0}
                  max={100000000}
                  step="0.0001"
                  required
                />
              </label>
              {Object.entries({
                discount: 'Desconto',
                freight: 'Frete',
                other: 'Outras despesas',
              })
                .filter(([k]) => !service || k === 'discount')
                .map(([k, t]) => (
                  <label key={k}>
                    {t} (R$)
                    <Input
                      name={k}
                      type="number"
                      min={0}
                      max={k === 'discount' ? undefined : 100000000}
                      step="0.01"
                      required
                      defaultValue={0}
                    />
                  </label>
                ))}
            </>
          )}
        </div>
        {editing ? (
          <>
            <p>
              A regra vale para todos os itens com a mesma classificação e
              cenário. Selecione os tributos aplicáveis.
            </p>
            {available(service).map((t) => (
              <ComponentFields key={t} tax={t} service={service} />
            ))}
            <Button type="submit">Publicar versão</Button>
          </>
        ) : (
          <>
            {variants.error && (
              <p role="alert">{errorMessage(variants.error)}</p>
            )}
            <div className="flex flex-wrap gap-2">
              <Button type="submit">Simular</Button>
              {can('fiscal.issue') && (
                <Button type="submit" variant="outline" value="save">
                  Calcular e arquivar
                </Button>
              )}
            </div>
          </>
        )}
      </fieldset>
      {error && <p role="alert">{error}</p>}
      {result && <Result {...result} />}
    </form>
  );
}
function Catalog(props: Props & { editing: boolean; refresh: () => void }) {
  const [q, search] = useState<string>();
  const [id, pick] = useState('');
  const products = useQuery({
    queryKey: ['tax-products', props.scope, q],
    enabled: q !== undefined,
    queryFn: () =>
      api.get<Product[]>('/products', { q, active: true, size: 50 }),
  });
  const item = products.data?.find((p) => p.id === id);
  return (
    <>
      <form
        className="flex items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          pick('');
          search(String(new FormData(e.currentTarget).get('q')).trim());
        }}
      >
        <label className="grow">
          Produto ou serviço
          <Input name="q" placeholder="Nome, SKU ou código de barras" />
        </label>
        <Button type="submit">Buscar</Button>
      </form>
      {products.isFetching && <p>Buscando…</p>}
      {products.error && <p role="alert">{errorMessage(products.error)}</p>}
      {products.data && (
        <label className="block">
          Até 50 resultados · Refine a busca se necessário
          <select
            className="block w-full rounded-md border p-2"
            value={id}
            onChange={(e) => pick(e.target.value)}
          >
            <option value="">
              {products.data.length
                ? 'Selecione o item'
                : 'Nenhum item ativo encontrado'}
            </option>
            {products.data.map((p) => (
              <option key={p.id} value={p.id}>
                {p.sku} · {p.name}
              </option>
            ))}
          </select>
        </label>
      )}
      {item && <Workspace key={item.id} {...props} product={item} />}
    </>
  );
}
function History({ base, scope }: Props) {
  const [id, setId] = useState('');
  const lookup = useQuery({
    queryKey: ['tax-history', scope, id],
    enabled: !!id,
    retry: false,
    queryFn: () => api.get<Snapshot>(base + '/calculations/' + id),
  });
  return (
    <>
      <form
        className="flex items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          const value = String(new FormData(e.currentTarget).get('id')).trim();
          if (value === id) void lookup.refetch();
          else setId(value);
        }}
      >
        <label className="grow">
          ID do cálculo arquivado
          <Input
            name="id"
            required
            pattern="[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}"
          />
        </label>
        <Button type="submit">Consultar</Button>
      </form>
      {lookup.isFetching && <p>Consultando…</p>}
      {lookup.error && <p role="alert">{explain(lookup.error)}</p>}
      {lookup.data && <Result data={lookup.data} saved />}
    </>
  );
}
export function TaxPanel(props: Props) {
  const { can } = useAuth();
  const [tab, setTab] = useState('');
  const rules = useQuery({
    queryKey: ['tax-rules', props.scope],
    enabled: tab === 'Regras',
    queryFn: () => api.get<Rule[]>(props.base + '/tax/rules'),
  });
  const settings = { ...props, base: props.base + '/tax' };
  return (
    <section className="space-y-4 rounded-xl border p-5">
      <h2 className="font-semibold">
        Tributação · {props.issuer.state} ·{' '}
        {props.issuer.regime === 'mei' ? 'MEI' : 'Simples Nacional'}
      </h2>
      <div className="flex flex-wrap gap-2">
        {['Regras', 'Nova versão', 'Simular', 'Histórico']
          .filter((t) => t !== 'Nova versão' || can('fiscal.manage'))
          .map((t) => (
            <Button
              type="button"
              key={t}
              variant={tab === t ? 'default' : 'outline'}
              onClick={() => setTab(t)}
            >
              {t}
            </Button>
          ))}
      </div>
      {tab === 'Regras' && (
        <>
          {rules.isPending
            ? 'Consultando…'
            : rules.error
              ? errorMessage(rules.error)
              : rules.data.length
                ? rules.data.map((r) => <RuleView rule={r} key={r.id} />)
                : 'Nenhuma regra publicada.'}
        </>
      )}
      {(tab === 'Nova versão' || tab === 'Simular') &&
        (can('products.read') ? (
          <Catalog
            key={tab}
            {...settings}
            editing={tab === 'Nova versão'}
            refresh={() => void rules.refetch()}
          />
        ) : (
          <p>É preciso acesso de leitura ao catálogo para buscar itens.</p>
        ))}
      {tab === 'Histórico' && <History {...settings} />}
    </section>
  );
}
